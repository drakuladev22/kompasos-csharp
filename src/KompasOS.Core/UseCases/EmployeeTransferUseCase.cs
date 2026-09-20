using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Employees;

/// <summary>
/// SPEC v2 Faza 3.3 — Filiallar-arası daimi köçürmə axını (Python <c>employee_transfer.py</c> köçürməsi).
/// <para>
/// <b>DEADLOCK-CRITICAL:</b> <c>can_approve_transfer_request</c> sonuncu daşıyıcısı itsə də sorğu
/// <see cref="WithdrawAsync"/> ilə bağlana bilməlidir — «kiməsə qərar vermək» deyil, «öz tələbindən əl çəkmək».
/// </para>
/// </summary>
public sealed class EmployeeTransferUseCase
{
    private readonly IEmployeeTransferRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// #29 — <c>can_approve_transfer_request</c> qapısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> təsdiq/rədd yolu YALNIZ <see cref="StoreScope"/> yoxlayırdı, yəni
    /// hər iki filiala çıxışı olan İSTƏNİLƏN aktor (məsələn <c>AllStores</c> scope-lu bir
    /// hesab) köçürməni təsdiqləyə bilərdi — flag kataloqda vardı, kod isə ona heç vaxt
    /// baxmırdı. Ekran əlavə edildiyi anda bu, real istismar səthinə çevrilərdi.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    /// <summary>
    /// İşçi aqreqatı — TƏSDİQİN ƏSL NƏTİCƏSİ buradan keçir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="ApproveInternalAsync"/> sorğunun statusunu
    /// <c>Approved</c> edib auditə «granted» yazırdı və BİTİRDİ — işçinin
    /// <c>store_id</c>-si HEÇ VAXT dəyişmirdi. <see cref="TransferDecidedEvent"/> yayılırdı,
    /// lakin layihədə onu dinləyən BİR handler belə yoxdur
    /// (<c>InProcessDomainEventDispatcher</c> başlığı bunu açıq yazır), yəni hadisə boşluğa
    /// gedirdi. Nəticədə HR «Təsdiqlə» düyməsini basır, ekranda «Təsdiqləndi» görür, işçi isə
    /// köhnə filialda qalırdı — köçürmənin özü heç vaxt baş vermirdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə məcburi (nullable deyil):</b> <see cref="ShiftSwapUseCase"/>-dəki
    /// <c>planning</c> portu opsionaldır və qoşulmayanda <c>matrix_skipped</c> auditi yazılır.
    /// Burada eyni güzəşt MƏHZ düzəldilən qüsuru geri qaytarardı: port qoşulmasa təsdiq yenə
    /// «baş verdi, amma heç nə dəyişmədi» olardı. Köçürmə üçün yazma OPSİONAL DEYİL — o,
    /// əməliyyatın özüdür.
    /// </para>
    /// </summary>
    private readonly IEmployeeRepository _employees;

    public EmployeeTransferUseCase(
        IEmployeeTransferRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        IPermissionService permissions,
        IEmployeeRepository employees)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
    }

    /// <summary>
    /// Təsdiq gözləyən köçürmə sorğuları. Səlahiyyət yoxdursa AÇIQ istisna atılır (fail-closed) —
    /// boş siyahı «sorğu yoxdur» kimi oxunardı və təsdiqçi gözləməyə davam edərdi.
    /// </summary>
    public async Task<IReadOnlyList<EmployeeTransferRequest>> PendingInboxAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid actorId, Guid? storeId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (storeId is Guid sid) actorStoreScope.Assert(sid, "transfer.inbox");

        await RequireApproverAsync(TenantScope.Create(tenantId), actorId, "transfer.inbox", ct)
            .ConfigureAwait(false);
        return await _repo.ListPendingAsync(tenantId, storeId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Təsdiq səlahiyyəti qapısı. Rədd edilən cəhd audit-ə yazılır: səlahiyyətsiz təsdiq
    /// cəhdi anti-fraud siqnalıdır və sükutla itməməlidir.
    /// </summary>
    private async Task RequireApproverAsync(
        TenantScope scope, Guid actorId, string operation, CancellationToken ct)
    {
        if (await _permissions
            .HasPermissionAsync(scope, actorId, Permission.CanApproveTransferRequest, ct)
            .ConfigureAwait(false)) return;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            "Filial köçürməsi üçün `can_approve_transfer_request` icazəsi tələb olunur.");
    }

    /// <summary>
    /// SELF-SERVICE köçürmə sorğusu — işçi ÖZ adına başqa filiala keçmək istəyir.
    ///
    /// <para>
    /// <b>Niyə ayrıca giriş nöqtəsi (K-17):</b> <see cref="SubmitAsync"/> scope-u HƏM mənbə,
    /// HƏM hədəf mağaza üçün yoxlayır — bu, MENECER yolu üçün düzgündür: kimisə köçürən
    /// şəxsin hər iki filial üzərində səlahiyyəti olmalıdır. Lakin kiosk işçisinin scope-u
    /// öz filialı ilə məhdudlaşır, ona görə həmin yoxlama self-service sorğunu STRUKTUR
    /// olaraq imkansız edirdi — işçi heç vaxt köçürmə istəyə bilməzdi.
    /// </para>
    ///
    /// <para>
    /// <b>Fərq prinsipialdır:</b> işçi hədəf filial üzərində QƏRAR VERMİR, ora keçməyi
    /// XAHİŞ EDİR. Qərarı HR/CEO <see cref="ApproveAsync"/> ilə verir və MƏHZ orada hər iki
    /// mağaza üzərində səlahiyyət tələb olunur. Eyni ayrım <see cref="WithdrawAsync"/>-də də
    /// var: «öz tələbindən əl çəkmək» ≠ «kiməsə qərar vermək».
    /// </para>
    ///
    /// <para>
    /// Python qarşılığı: <c>presentation/controllers/transfer_requests.py::_submit</c> →
    /// <c>transfer_requests.submit(tenant_id, employee, to_store_id, reason)</c> — orada da
    /// mənbə filial İŞÇİDƏN törəyir və hədəf üzərində heç bir səlahiyyət yoxlanmır.
    /// </para>
    /// </summary>
    /// <param name="requesterId">
    /// Çağıranın kimliyi. <paramref name="employeeId"/>-dən fərqlidirsə əməliyyat RƏDD edilir —
    /// bu yol yalnız öz sorğunu yaratmaq üçündür, başqasının adına sorğu vermək üçün deyil.
    /// </param>
    public async Task<TransferResult> SubmitOwnAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requesterId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        if (requesterId != employeeId)
        {
            // Başqasının adına self-service sorğu YARADILA BİLMƏZ — belə hal menecer
            // yoludur və hər iki mağaza üzərində səlahiyyət tələb edir.
            throw new UnauthorizedAccessException(
                "Self-service köçürmə sorğusu yalnız öz adınıza yaradıla bilər.");
        }

        // YALNIZ mənbə mağaza yoxlanılır: işçi öz filialındadır. Hədəf üzərində səlahiyyət
        // TƏLƏB OLUNMUR — qərar mərhələsi (`ApproveAsync`) onu onsuz da yoxlayır.
        actorStoreScope.Assert(fromStoreId, "transfer.submit_own");

        return await SubmitInternalAsync(
            tenantId, requestedBy: requesterId, employeeId, fromStoreId, toStoreId,
            reason, effectiveDate, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Köçürmə sorğusu göndərir (MENECER yolu).
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration:</b> sorğu-verən aktor həm mənbə
    /// (<paramref name="fromStoreId"/>) həm də hədəf (<paramref name="toStoreId"/>) mağazaya çıxışı
    /// olmalıdır. Store Manager öz mağazasından başqa mağazaya işçi köçürməyə cəhd etsə,
    /// hədəf mağaza scope-dan kənar olduğu üçün atılır. HR/CEO/Root <see cref="StoreScopeCategory.AllStores"/>
    /// ilə hər iki tərəfə çıxış tapır.
    /// </para>
    /// <para>
    /// İşçinin ÖZ adına verdiyi sorğu üçün <see cref="SubmitOwnAsync"/> istifadə olunur —
    /// orada hədəf mağaza üzərində səlahiyyət tələb olunmur (bax həmin metodun izahı).
    /// </para>
    /// </summary>
    /// <param name="requesterId">
    /// Sorğunu HƏQİQƏTƏN yaradan şəxs.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> bu parametr yox idi və sorğu həmişə <c>requestedBy: employeeId</c>
    /// ilə yazılırdı — yəni menecer başqasının adına köçürmə açanda sənəd də, audit sətri də
    /// «işçi özü istəyib» deyirdi. İki nəticəsi vardı: (1) audit jurnalı əməliyyatı SƏHV
    /// şəxsə bağlayırdı — CLAUDE.md §5-in «hər manual əməliyyat auditə düşür» qaydası yazının
    /// DÜZGÜN aktoru göstərməsini nəzərdə tutur; (2) <see cref="WithdrawAsync"/>
    /// <c>RequestedBy</c>-a baxır, ona görə sorğunu yaratmış menecer onu geri çəkə bilmirdi,
    /// əvəzində heç vaxt istəməmiş işçi çəkə bilirdi — tam tərsinə.
    /// </para>
    /// </param>
    public async Task<TransferResult> SubmitAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requesterId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(fromStoreId, "transfer.submit");
        actorStoreScope.Assert(toStoreId, "transfer.submit");
        return await SubmitInternalAsync(
            tenantId, requestedBy: requesterId, employeeId, fromStoreId, toStoreId,
            reason, effectiveDate, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer from+to scope check tələb edir.")]
    public Task<TransferResult> SubmitAsync(
        Guid tenantId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate = null,
        CancellationToken ct = default) =>
        // Köhnə imzada sorğuçu ayrıca verilmir — davranış OLDUĞU KİMİ saxlanılır
        // (işçi = sorğuçu), çünki bu yol artıq köhnəlmişdir və dəyişiklik onu işlədən
        // çağırışların mənasını səssizcə dəyişərdi.
        SubmitInternalAsync(tenantId, requestedBy: employeeId, employeeId, fromStoreId, toStoreId,
            reason, effectiveDate, ct);

    private async Task<TransferResult> SubmitInternalAsync(
        Guid tenantId, Guid requestedBy, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        // Bir işçinin AÇIQ transfer sorğusu varsa ikincisi bloklanır.
        var openRequest = await _repo.FindOpenForEmployeeAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (openRequest is not null)
        {
            await _audit.WriteAsync("transfer.submit.already_open", requestedBy, auditScope, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.AlreadyOpen, openRequest);
        }

        EmployeeTransferRequest request;
        try
        {
            request = new EmployeeTransferRequest(
                requestId: Guid.NewGuid(), tenantId: tenantId,
                employeeId: employeeId,
                fromStoreId: fromStoreId, toStoreId: toStoreId,
                reason: reason, requestedBy: requestedBy, createdAt: now,
                effectiveDate: effectiveDate);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("transfer.submit.invalid", requestedBy, auditScope, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        // Aktor = sorğunu yaradan. Əvvəl həmişə `employeeId` yazılırdı, yəni menecerin
        // əməliyyatı işçinin adına düşürdü (bax `SubmitAsync` → `requesterId` izahı).
        await _audit.WriteAsync($"transfer.submit.pending:{employeeId}", requestedBy, auditScope, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }

    /// <summary>Approve — Wave 13 D9: aktor həm mənbə həm hədəf mağazaya çıxışlı olmalıdır.</summary>
    public async Task<TransferResult> ApproveAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new TransferResult(TransferOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.FromStoreId, "transfer.approve");
        actorStoreScope.Assert(loaded.ToStoreId, "transfer.approve");
        await RequireApproverAsync(TenantScope.Create(tenantId), approverId, "transfer.approve", ct)
            .ConfigureAwait(false);
        return await ApproveInternalAsync(tenantId, requestId, approverId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer scope check tələb edir.")]
    public Task<TransferResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct = default) =>
        ApproveInternalAsync(tenantId, requestId, approverId, ct);

    private async Task<TransferResult> ApproveInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new TransferResult(TransferOutcome.NotFound, null);

        // QÜVVƏYƏ MİNMƏ TARİXİ QAPISI — `request.Approve()`-dan ƏVVƏL.
        //
        // Gələcək tarixli sorğunu indi təsdiqləmək üç yoldan biri deməkdir: (a) işçini
        // vaxtından əvvəl köçürmək, (b) «təsdiqləndi» yazıb köçürməni HEÇ VAXT etməmək
        // (məhz düzəldilən qüsur — layihədə planlayıcı yoxdur, yəni gecikmiş köçürməni
        // icra edəcək heç nə yoxdur), (c) tarixi gözləmək. Yeganə dürüst variant (c)-dir:
        // qapı BAĞLI qalır və səbəb AÇIQ deyilir. Sorğu `PendingApproval` qalır, tarix
        // çatanda eyni düymə işləyir.
        //
        // Sərhəd `>`-dir: qüvvəyə minmə GÜNÜNÜN özü artıq qanuni təsdiq günüdür.
        // «Bugün» server saatından gəlir — terminalın yerli saatı yox (TIME-1).
        if (request.EffectiveDate is DateOnly effective &&
            effective > DateOnly.FromDateTime(now.UtcDateTime))
        {
            await _audit.WriteAsync(
                $"transfer.approve.not_yet_effective:{effective:yyyy-MM-dd}", approverId, auditScope, ct)
                .ConfigureAwait(false);
            return new TransferResult(TransferOutcome.NotYetEffective, request);
        }

        try { request.Approve(approverId, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("transfer.approve.invalid_or_self", approverId, auditScope, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.InvalidState, request);
        }

        // ── SIRA QƏSDƏN BELƏDİR: İŞÇİ ƏVVƏL KÖÇÜR, STATUS SONRA ─────────────────────
        //
        // Eyni mülahizə `ShiftSwapUseCase.ApproveInternalAsync`-dədir və səbəb eynidir:
        // işçinin köçürülməsi İDEMPOTENTdir (eyni `store_id`-ni iki dəfə yazmaq zərərsizdir),
        // status kommiti isə BİRDƏFƏLİKDİR — `RequirePending` ikinci təsdiqi bloklayır.
        //
        // Status əvvəl yazılsaydı və köçürmə sınsaydı, sorğu «Təsdiqləndi» kimi kommit
        // olunmuş, işçi isə köhnə filialda qalmış olardı və TƏKRAR CƏHD STRUKTUR OLARAQ
        // BAĞLI olardı — vəziyyət yalnız əl ilə SQL-lə düzələrdi. Bu sıra ilə köçürmə
        // uğurlu olub status yazısı sınsa, sorğu `PendingApproval` qalır və HR-in təkrar
        // «Təsdiqlə» kliki eyni köçürməni yenidən yazıb statusu kommit edir.
        var employee = await _employees.GetByIdAsync(tenantId, request.EmployeeId, ct).ConfigureAwait(false);
        if (employee is null)
        {
            // Sükutla keçmək olmaz: sorğu var, işçi yoxdur — bu, məlumat uyğunsuzluğudur
            // və təsdiq KOMMİT EDİLMİR (yuxarıdakı `Approve()` yalnız yaddaşdadır).
            await _audit.WriteAsync(
                $"transfer.approve.employee_missing:{request.EmployeeId}", approverId, auditScope, ct)
                .ConfigureAwait(false);
            return new TransferResult(TransferOutcome.NotFound, request);
        }

        employee.ChangeStore(request.ToStoreId);
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            $"transfer.approve.granted:{request.EmployeeId}:{request.FromStoreId}->{request.ToStoreId}",
            approverId, auditScope, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }

    /// <summary>Reject — Wave 13 D9: aktor həm mənbə həm hədəf mağazaya çıxışlı olmalıdır.</summary>
    public async Task<TransferResult> RejectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new TransferResult(TransferOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.FromStoreId, "transfer.reject");
        actorStoreScope.Assert(loaded.ToStoreId, "transfer.reject");
        await RequireApproverAsync(TenantScope.Create(tenantId), approverId, "transfer.reject", ct)
            .ConfigureAwait(false);
        return await RejectInternalAsync(tenantId, requestId, approverId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer scope check tələb edir.")]
    public Task<TransferResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default) =>
        RejectInternalAsync(tenantId, requestId, approverId, reason, ct);

    private async Task<TransferResult> RejectInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new TransferResult(TransferOutcome.NotFound, null);

        try { request.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            return new TransferResult(TransferOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("transfer.reject.done", approverId, auditScope, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }

    /// <summary>İşçi öz sorğusunu geri çəkir — DEADLOCK həlli.
    /// <para>Wave 13 D9: aktorun scope-u sorğunun MƏNBƏ mağazasını əhatə etməlidir (işçi onsuz da
    /// oradan gəlir); HR-in AllStores scope-u da keçir. Bu, deadlock-critical yolun struktur zəmanətini
    /// pozmur — self-withdraw hələ də sanki tələb olunur, sadəcə cross-store spoofing bloklanır.</para>
    /// </summary>
    public async Task<TransferResult> WithdrawAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid employeeId, string? reason = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new TransferResult(TransferOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.FromStoreId, "transfer.withdraw");
        return await WithdrawInternalAsync(tenantId, requestId, employeeId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer scope check tələb edir.")]
    public Task<TransferResult> WithdrawAsync(
        Guid tenantId, Guid requestId, Guid employeeId, string? reason = null,
        CancellationToken ct = default) =>
        WithdrawInternalAsync(tenantId, requestId, employeeId, reason, ct);

    private async Task<TransferResult> WithdrawInternalAsync(
        Guid tenantId, Guid requestId, Guid employeeId, string? reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new TransferResult(TransferOutcome.NotFound, null);
        // Yalnız sorğu sahibi geri çəkə bilər — auditə düşən şəxs sorğuçu olsun.
        if (request.RequestedBy != employeeId)
            return new TransferResult(TransferOutcome.Unauthorized, request);

        try { request.Withdraw(now, reason); }
        catch (InvalidOperationException)
        {
            return new TransferResult(TransferOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("transfer.withdraw.done", employeeId, auditScope, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }
}

public enum TransferOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    AlreadyOpen = 5,
    Unauthorized = 6,
    /// <summary>
    /// Qüvvəyə minmə tarixi HƏLƏ ÇATMAYIB — təsdiq o günə qədər bağlıdır.
    /// <para>
    /// Layihədə gecikmiş köçürməni icra edəcək planlayıcı YOXDUR, ona görə indi təsdiqləmək
    /// ya işçini vaxtından əvvəl köçürər, ya da «təsdiqləndi, amma heç nə olmadı» illüziyası
    /// yaradardı. Sorğu gözləmədə qalır.
    /// </para>
    /// </summary>
    NotYetEffective = 7,
}

public sealed record TransferResult(TransferOutcome Outcome, EmployeeTransferRequest? Request);
