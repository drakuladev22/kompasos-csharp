using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Shifts;

/// <summary>
/// SPEC bölmə 3 — Növbə dəyişmə sorğusu axını (Python <c>shift_scheduling.py::ShiftSwapUseCase</c>
/// köçürməsi).
/// <para>
/// <b>Struktur qaydalar:</b> (1) sorğu təqvimə TOXUNMUR — təsdiqdən sonra matris
/// <see cref="ShiftPlanningUseCase.ApplyAssignmentAsync"/> ilə yenilənir; (2) Store Manager
/// TƏSDİQ ETMİR, yalnız <see cref="AttachManagerNoteAsync"/>; (3) işçi öz sorğusuna özü qərar
/// verə bilməz.
/// </para>
/// <para>
/// <b>ÖZ YAZMA MƏNTİQİ QURULMUR:</b> bölmə 3 açıq tələb qoyur ki, təsdiqlənmiş swap Shift
/// Matrix-i «admin-redaktə mexanizmi ilə eyni yeniləmə funksiyasından istifadə edərək» yeniləsin.
/// Ona görə bu sinif <see cref="ShiftPlanningUseCase"/>-i asılılıq kimi alır. İki ayrı yazma yolu
/// olsaydı, biri konflikt yoxlamasını edərdi, digəri etməzdi.
/// </para>
/// <para>
/// <b>SƏHV SİQNALI: nəticə obyekti, istisna deyil.</b> Python versiyası
/// <c>ShiftRequestError</c>/<c>ShiftPermissionError</c> atırdı; C# tərəfdə bu sinif artıq
/// <see cref="ShiftSwapResult"/> müqaviləsi ilə mövcuddur və UI onu gözləyir. Ona görə YENİ
/// qaydalar da (modul toggle, keçmiş tarix, irəli pəncərə, təkrar sorğu, səlahiyyət) YENİ
/// <see cref="ShiftSwapOutcome"/> dəyərləri kimi gəlir — QAYDANIN ÖZÜ dəyişmir, yalnız siqnal
/// kanalı sinfin mövcud konvensiyasına uyğunlaşır. Siyahı qaytaran YENİ metodlar
/// (<see cref="PendingInboxAsync"/>) isə nəticə obyekti daşımadığı üçün Python kimi
/// <see cref="ShiftPermissionException"/> atır.
/// </para>
/// </summary>
public sealed class ShiftSwapUseCase
{
    /// <summary>Feature Toggle açarı — <c>FeatureModule.SHIFT_SWAP</c> ilə eyni sətir.</summary>
    public const string ShiftSwapModuleKey = "SHIFT_SWAP";

    private readonly IShiftSwapRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly IPermissionService _permissions;
    private readonly ShiftPlanningUseCase? _planning;
    private readonly IShiftSwapNotifier? _notifier;
    private readonly ISystemLimits? _limits;
    private readonly IFeatureModuleToggles? _toggles;

    /// <summary>
    /// Mağazanın saat qurşağı — «bugün» anlayışının mənbəyi.
    /// <para>
    /// <b>Opsionaldır, çünki</b> <c>storeId</c> imzada onsuz da nullable-dır: mağaza məlum
    /// olmayan çağırış üçün qurşaq da məlum deyil. Port qoşulmayanda davranış SÜKUTLA
    /// dəyişmir — hal audit sətri ilə görünür (bax <see cref="ResolveTodayAsync"/>).
    /// </para>
    /// </summary>
    private readonly IStoreTimeZoneReader? _stores;

    /// <param name="planning">
    /// Təsdiqdən sonra matrisi yeniləyən ORTAQ funksiya. İSTƏYƏ BAĞLIDIR yalnız ona görə ki,
    /// test/bootstrap qurulmaları onu qoşmadan da sinfi yarada bilsin; <c>null</c> halında
    /// təsdiq matrisə TOXUNMUR və bu fakt auditə <c>swap.approve.matrix_skipped</c> kimi
    /// yazılır — sükutla itməsin. Production DI onu MÜTLƏQ ötürməlidir.
    /// </param>
    /// <param name="limits">
    /// ROOT parametrlərinə (<c>SHIFT_SWAP_MAX_LEAD_DAYS</c>, <c>SHIFT_SWAP_HISTORY_PAGE_SIZE</c>)
    /// açılan pəncərə. <c>null</c> halında <see cref="DefaultLimits"/> fallback-ı işləyir.
    /// </param>
    /// <param name="toggles">
    /// <c>SHIFT_SWAP</c> modulunun açıq/bağlı vəziyyəti. <c>null</c> = modul açıq sayılır
    /// (fallback), çünki toggle oxunmaması işçinin sorğu göndərməsini dayandırmamalıdır.
    /// </param>
    public ShiftSwapUseCase(
        IShiftSwapRepository repo,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog audit,
        IPermissionService permissions,
        ShiftPlanningUseCase? planning = null,
        IShiftSwapNotifier? notifier = null,
        ISystemLimits? limits = null,
        IFeatureModuleToggles? toggles = null,
        IStoreTimeZoneReader? stores = null)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _permissions = permissions;
        _planning = planning;
        _notifier = notifier;
        _limits = limits;
        _toggles = toggles;
        _stores = stores;
    }

    /// <summary>
    /// «Bugün» — MAĞAZANIN təqvim günü.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> həm göndərmə, həm qərar yolu <c>DateOnly.FromDateTime(now.UtcDateTime)</c>
    /// işlədirdi. Bakı UTC+4-dür: yerli 00:00–04:00 arasında UTC hələ ƏVVƏLKİ gündədir, yəni
    /// hər gecə dörd saat ərzində KEÇMİŞ tarixə sorğu qəbul edilirdi və irəli pəncərə bir gün
    /// genişlənirdi. Layihə bu naxışı artıq qüsur kimi sənədləşdirib
    /// (<c>WorkDateResolver</c> başlığı) və hazır alət verib.
    /// </para>
    /// <para>
    /// <b>Qurşaq məlum olmayanda</b> (mağaza verilməyib və ya port qoşulmayıb) davranış
    /// UTC-də qalır, LAKİN sükutla yox: audit sətri yazılır. Uydurma qurşaq seçmək daha
    /// pisdir — o, səhvi gizlədib «düzəldilmiş» görünüş yaradardı.
    /// </para>
    /// </summary>
    private async Task<DateOnly> ResolveTodayAsync(
        TenantScope scope, Guid? storeId, Guid actorId, DateTimeOffset now, CancellationToken ct)
    {
        if (_stores is not null && storeId is Guid store)
        {
            var tzId = await _stores.GetStoreTimeZoneAsync(scope, store, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(tzId))
            {
                var tz = Domain.Attendance.WorkDateResolver.TimeZoneFor(tzId);
                return Domain.Attendance.WorkDateResolver.Resolve(now, tz);
            }
        }

        await _audit.WriteAsync("swap.timezone_unresolved", actorId, scope, ct).ConfigureAwait(false);
        return DateOnly.FromDateTime(now.UtcDateTime);
    }

    // ─────────────────────────── GÖNDƏR ─────────────────────────── //

    /// <summary>
    /// İşçi Ana Ekranından «Növbə Dəyişmə Sorğusu».
    /// <para>
    /// Təqvimə TOXUNULMUR — status <see cref="SwapStatus.PendingApproval"/> olur və işçi öz
    /// standart növbəsinə çıxmağa məcburdur (bölmə 3).
    /// </para>
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration:</b> optional <paramref name="storeId"/>
    /// verilibsə, aktorun scope-u həmin mağazanı əhatə etməlidir.
    /// </para>
    /// </summary>
    public async Task<ShiftSwapResult> SubmitAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid employeeId, DateOnly targetDate, string reason,
        Guid? requestedModeId = null, Guid? storeId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (storeId is Guid sid)
            actorStoreScope.Assert(sid, "swap.submit");
        return await SubmitInternalAsync(tenantId, employeeId, targetDate, reason, requestedModeId, storeId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — shift swap mağaza scope check tələb edir.")]
    public Task<ShiftSwapResult> SubmitAsync(
        Guid tenantId, Guid employeeId, DateOnly targetDate, string reason,
        Guid? requestedModeId = null, Guid? storeId = null,
        CancellationToken ct = default) =>
        SubmitInternalAsync(tenantId, employeeId, targetDate, reason, requestedModeId, storeId, ct);

    private async Task<ShiftSwapResult> SubmitInternalAsync(
        Guid tenantId, Guid employeeId, DateOnly targetDate, string reason,
        Guid? requestedModeId, Guid? storeId,
        CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);

        // Feature Toggle YALNIZ burada yoxlanılır — bölmə 3 RETROAKTİV TƏSİR QAYDASI: modul
        // söndürülsə belə mövcud gözləyən sorğular öz axınını normal tamamlayır, ona görə
        // Approve/Reject-də bu yoxlama YOXDUR.
        if (!await IsModuleEnabledAsync(scope, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("swap.submit.module_disabled", employeeId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.ModuleDisabled, null);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var today = await ResolveTodayAsync(scope, storeId, employeeId, now, ct).ConfigureAwait(false);
        if (targetDate < today)
        {
            await _audit.WriteAsync("swap.submit.past_date", employeeId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.PastDate, null);
        }

        // ÇAĞIRIŞ ANINDA oxunur: Root pəncərəni dəyişən kimi növbəti sorğu yeni hədlə
        // yoxlanmalıdır — proses yenidən başladılması tələb etmək parametri faktiki olaraq
        // buraxılışa bağlayardı.
        var maxLeadDays = await LimitAsync(scope, SystemLimitKey.ShiftSwapMaxLeadDays, ct).ConfigureAwait(false);
        if (targetDate.DayNumber - today.DayNumber > maxLeadDays)
        {
            await _audit.WriteAsync($"swap.submit.lead_window_exceeded:{maxLeadDays}", employeeId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.LeadWindowExceeded, null);
        }

        var duplicate = await _repo.FindOpenForDateAsync(tenantId, employeeId, targetDate, ct).ConfigureAwait(false);
        if (duplicate is not null)
        {
            await _audit.WriteAsync("swap.submit.duplicate_open", employeeId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.DuplicateOpenRequest, duplicate);
        }

        ShiftSwapRequest request;
        try
        {
            request = new ShiftSwapRequest(
                requestId: Guid.NewGuid(), tenantId: tenantId,
                employeeId: employeeId, targetDate: targetDate,
                reason: reason, createdAt: now,
                requestedModeId: requestedModeId, storeId: storeId);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("swap.submit.short_reason", employeeId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.submit.pending", employeeId, scope, ct).ConfigureAwait(false);

        if (_notifier is not null)
            await _notifier.NotifySwapPendingAsync(tenantId, targetDate, request.Reason, ct).ConfigureAwait(false);

        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }

    // ─────────────────────────── INBOX ─────────────────────────── //

    /// <summary>
    /// <see cref="Permission.CanApproveShiftSwap"/> sahibinin təsdiq növbəsi.
    /// Səlahiyyət yoxdursa <see cref="ShiftPermissionException"/> atılır (fail-closed).
    /// </summary>
    public async Task<IReadOnlyList<ShiftSwapRequest>> PendingInboxAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid actorId, Guid? storeId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (storeId is Guid sid)
            actorStoreScope.Assert(sid, "swap.inbox");

        var scope = TenantScope.Create(tenantId);
        await RequireApproverAsync(scope, actorId, "swap.inbox", ct).ConfigureAwait(false);
        return await _repo.ListPendingAsync(tenantId, storeId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// İşçinin öz sorğu tarixçəsi — SƏLAHİYYƏT TƏLƏB OLUNMUR (öz məlumatına baxır).
    /// Səhifə ölçüsü ROOT parametrindəndir (<c>SHIFT_SWAP_HISTORY_PAGE_SIZE</c>).
    /// </summary>
    public async Task<IReadOnlyList<ShiftSwapRequest>> MyRequestsAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var pageSize = await LimitAsync(scope, SystemLimitKey.ShiftSwapHistoryPageSize, ct).ConfigureAwait(false);
        return await _repo.ListForEmployeeAsync(tenantId, employeeId, pageSize, ct).ConfigureAwait(false);
    }

    // ─────────────────────────── MENECER QEYDİ ─────────────────────────── //

    /// <summary>
    /// Store Manager-in tövsiyəsi — TƏSDİQ DEYİL (bölmə 3). STATUSU DƏYİŞMİR.
    /// <para>
    /// Səlahiyyət olaraq <see cref="Permission.CanFillDailyAttendance"/> yoxlanılır: bu, Store
    /// Manager-in öz mağazasına aid olduğunu göstərən mövcud flag-dir və ona TƏSDİQ hüququ
    /// VERMİR — struktur zəmanət odur ki, bu metod <see cref="ShiftSwapRequest.Status"/>-a
    /// toxunmur.
    /// </para>
    /// </summary>
    /// <summary>
    /// Wave 13 D9 davamı: qeyd də sorğunun mağazası ilə məhdudlaşır. Qeyd statusu dəyişmir,
    /// LAKİN sorğunun sənədinə düşür və qərar verənin gördüyü mətndir — başqa mağazanın
    /// sənədinə yazmaq üçün əsas yoxdur.
    /// </summary>
    public async Task<ShiftSwapResult> AttachManagerNoteAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid managerId, string note,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);
        if (loaded.StoreId is Guid sid)
            actorStoreScope.Assert(sid, "swap.manager_note");
        return await AttachManagerNoteInternalAsync(tenantId, requestId, managerId, note, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — qeyd sorğunun mağazasına bağlıdır.")]
    public Task<ShiftSwapResult> AttachManagerNoteAsync(
        Guid tenantId, Guid requestId, Guid managerId, string note,
        CancellationToken ct = default) =>
        AttachManagerNoteInternalAsync(tenantId, requestId, managerId, note, ct);

    private async Task<ShiftSwapResult> AttachManagerNoteInternalAsync(
        Guid tenantId, Guid requestId, Guid managerId, string note,
        CancellationToken ct)
    {
        var (_, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);

        var scope = TenantScope.Create(tenantId);
        if (!await _permissions.HasPermissionAsync(scope, managerId, Permission.CanFillDailyAttendance, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("swap.manager_note.denied", managerId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.PermissionDenied, request);
        }

        try { request.AttachManagerNote(managerId, note); }
        catch (InvalidOperationException)
        {
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.manager_note.attached", managerId, scope, ct).ConfigureAwait(false);
        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }

    // ─────────────────────────── QƏRAR ─────────────────────────── //

    /// <summary>Approve — Wave 13 D9: sorğunun StoreId-si (varsa) scope-da olmalıdır.</summary>
    public async Task<ShiftSwapResult> ApproveAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid approverId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);
        if (loaded.StoreId is Guid sid)
            actorStoreScope.Assert(sid, "swap.approve");
        return await ApproveInternalAsync(tenantId, requestId, approverId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — shift swap mağaza scope check tələb edir.")]
    public Task<ShiftSwapResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId,
        CancellationToken ct = default) =>
        ApproveInternalAsync(tenantId, requestId, approverId, ct);

    /// <summary>«Təsdiqlə» — Shift Matrix EYNİ funksiya ilə yenilənir (bölmə 3).</summary>
    private async Task<ShiftSwapResult> ApproveInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId,
        CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var scope = TenantScope.Create(tenantId);
        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);

        if (!await _permissions.HasPermissionAsync(scope, approverId, Permission.CanApproveShiftSwap, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("swap.approve.denied", approverId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.PermissionDenied, request);
        }

        // KÖHNƏLMİŞ SORĞU QAPISI. Göndərmə yolunda (`SubmitInternalAsync`) keçmiş tarix
        // rədd edilir, qərar yolunda isə yoxlama YOX idi: bir həftə növbədə qalmış sorğu
        // təsdiqlənəndə `ApplyAssignmentAsync` ARTIQ İŞLƏNMİŞ günü istirahət gününə
        // çevirirdi. Bu, sadəcə təqvim səhvi deyil — həmin günün gecikmə hesablamasının
        // istinad nöqtəsi (planlaşdırılmış başlanğıc) itir və cərimə səhv hesablanır.
        // Sərhəd `<`-dir (`<=` DEYİL): hədəf günün ÖZÜ hələ qanuni təsdiq günüdür.
        // «Bugün» göndərmə yolu ilə EYNİ mənbədən gəlir — iki fərqli təqvim sorğunun
        // qəbul edilib təsdiq mərhələsində rədd olunmasına gətirərdi.
        var approvalToday = await ResolveTodayAsync(
            scope, request.StoreId, approverId, now, ct).ConfigureAwait(false);
        if (request.TargetDate < approvalToday)
        {
            await _audit.WriteAsync("swap.approve.past_date", approverId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.PastDate, request);
        }

        try { request.Approve(approverId, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("swap.approve.self_or_decided", approverId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidState, request);
        }

        // ── SIRA QƏSDƏN BELƏDİR: MATRİS ƏVVƏL, STATUS SONRA ────────────────────────
        //
        // Bölmə 3: təsdiqdən sonra təqvim yenilənir. Sorğuda iş rejimi göstərilməyibsə bu,
        // «həmin gün işləmək istəmirəm» deməkdir → istirahət günü.
        //
        // <b>Nə sınmışdı:</b> əvvəl `SaveAsync` (status = Approved) BİRİNCİ gedirdi və
        // matris yazısı sonra. `ApplyAssignmentAsync` isə açıq istisna ata bilir (bağlantı
        // yoxdursa) — bu halda sorğu «Təsdiqləndi» kimi KOMMİT olunmuş qalırdı, matris isə
        // köhnə. Təkrar cəhd struktur olaraq bağlıdır (`RequirePending` → ikinci təsdiq
        // `InvalidState` qaytarır), yəni vəziyyət ƏLLƏ DÜZƏLƏ BİLMİRDİ.
        //
        // Yeni sıra kompensasiya tələb etmir, çünki matris yazısı İDEMPOTENTdir
        // (`SaveAssignmentAsync` → `ON CONFLICT (employee_id, shift_date) DO UPDATE`):
        // matris yazılıb `SaveAsync` sınsa, sorğu `PendingApproval` qalır və HR-in təkrar
        // «Təsdiqlə» kliki eyni təyinatı yenidən yazıb statusu kommit edir. Tərs
        // istiqamətdə isə «status təsdiqli, matris köhnə» vəziyyəti artıq yarana bilmir.
        //
        // Hadisə dispatch-i `SaveAsync`-dən SONRA qalır (CLAUDE.md §6): commit olmamış
        // dəyişiklik heç vaxt yayılmır.
        ShiftChangeResult? change = null;
        if (_planning is not null)
        {
            change = await _planning.ApplyAssignmentAsync(
                scope, approverId, request.EmployeeId, request.TargetDate,
                isOffDay: request.RequestedModeId is null,
                workModeId: request.RequestedModeId,
                source: ShiftSource.ShiftSwap, ct,
                // Filial ötürülür ki, təsdiq nəticəsində mağazanın işçisiz qalması
                // XƏBƏRDARLIQ kimi qayıtsın. Məhz bu axın onu doğurur: gün istirahətə
                // çevrilir və növbəni heç kim örtmür (bax `StaffingConflictsAsync`).
                employeeStoreId: request.StoreId).ConfigureAwait(false);
        }
        else
        {
            await _audit.WriteAsync("swap.approve.matrix_skipped", approverId, scope, ct).ConfigureAwait(false);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);

        await _audit.WriteAsync(
            $"swap.approve.granted:{request.Id}:{request.TargetDate:yyyy-MM-dd}", approverId, scope, ct)
            .ConfigureAwait(false);

        if (_notifier is not null)
            await _notifier.NotifySwapDecidedAsync(
                tenantId, request.EmployeeId, approved: true, request.TargetDate,
                decisionReason: null, isCritical: false, ct).ConfigureAwait(false);

        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request, change);
    }

    /// <summary>
    /// «Rədd Et» — Wave 13 D9: sorğunun StoreId-si (varsa) scope-da olmalıdır.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="ApproveAsync"/> mağaza kəsimini yoxlayırdı, rədd yolu
    /// isə YOX. Yəni yalnız C mağazasına çıxışı olan təsdiqçi A mağazasının sorğusunu
    /// təsdiqləyə bilmirdi, amma RƏDD EDƏ bilirdi. Rədd də bağlayıcı qərardır: işçi həmin
    /// gün işə çıxmağa məcbur qalır, ona kritik bildiriş gedir və audit sətri rədd edənin
    /// adına yazılır. «Daha az təhlükəli» olması qapını götürməyə əsas vermir —
    /// asimmetriya özü qüsurdur.
    /// </para>
    /// </summary>
    public async Task<ShiftSwapResult> RejectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);
        if (loaded.StoreId is Guid sid)
            actorStoreScope.Assert(sid, "swap.reject");
        return await RejectInternalAsync(tenantId, requestId, approverId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — rədd də bağlayıcı qərardır.")]
    public Task<ShiftSwapResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default) =>
        RejectInternalAsync(tenantId, requestId, approverId, reason, ct);

    private async Task<ShiftSwapResult> RejectInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var scope = TenantScope.Create(tenantId);
        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);

        if (!await _permissions.HasPermissionAsync(scope, approverId, Permission.CanApproveShiftSwap, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("swap.reject.denied", approverId, scope, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.PermissionDenied, request);
        }

        try { request.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.reject.done", approverId, scope, ct).ConfigureAwait(false);

        // E-poçt fallback-ı ilə göndərilir (isCritical): işçi tətbiqi açmaya bilər, amma həmin
        // gün işə çıxmalı olduğunu MÜTLƏQ bilməlidir.
        if (_notifier is not null)
            await _notifier.NotifySwapDecidedAsync(
                tenantId, request.EmployeeId, approved: false, request.TargetDate,
                request.DecisionReason, isCritical: true, ct).ConfigureAwait(false);

        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }

    // ─────────────────────────── KÖMƏKÇİ ─────────────────────────── //

    /// <summary>Sorğunu tapır; yoxdursa <see cref="SwapNotFoundException"/> (Python <c>_require_request</c>).</summary>
    public async Task<ShiftSwapRequest> RequireRequestAsync(
        Guid tenantId, Guid requestId, CancellationToken ct = default)
    {
        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) throw new SwapNotFoundException(requestId);
        return request;
    }

    private async Task RequireApproverAsync(TenantScope scope, Guid actorId, string operation, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanApproveShiftSwap, ct).ConfigureAwait(false))
            return;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new ShiftPermissionException(
            $"«{PermissionCatalog.DbKey(Permission.CanApproveShiftSwap)}» səlahiyyəti yoxdur (actor={actorId})",
            "Növbə dəyişmə sorğusuna qərar vermək səlahiyyətiniz yoxdur.");
    }

    private async Task<bool> IsModuleEnabledAsync(TenantScope scope, CancellationToken ct)
    {
        if (_toggles is null) return true;
        return await _toggles.IsEnabledAsync(scope, ShiftSwapModuleKey, ct).ConfigureAwait(false);
    }

    private async Task<int> LimitAsync(TenantScope scope, SystemLimitKey key, CancellationToken ct)
    {
        if (_limits is not null)
            return await _limits.GetIntAsync(scope, key, ct).ConfigureAwait(false);

        return int.TryParse(DefaultLimits.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }
}

public enum ShiftSwapOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    /// <summary><c>SHIFT_SWAP</c> Feature Toggle söndürülüb — YALNIZ yeni sorğuda (retroaktiv təsir yoxdur).</summary>
    ModuleDisabled = 5,
    /// <summary>Keçmiş tarixə sorğu mənasızdır.</summary>
    PastDate = 6,
    /// <summary><c>SHIFT_SWAP_MAX_LEAD_DAYS</c> pəncərəsindən uzaq tarix.</summary>
    LeadWindowExceeded = 7,
    /// <summary>Həmin tarix üçün artıq təsdiq gözləyən sorğu var.</summary>
    DuplicateOpenRequest = 8,
    /// <summary>Aktorda tələb olunan <c>can_*</c> flag-i yoxdur.</summary>
    PermissionDenied = 9,
}

/// <summary>
/// <paramref name="Change"/> YALNIZ təsdiq axınında dolur — təsdiqin matrisə təsirini
/// (və doğurduğu <see cref="ScheduleConflict"/>-ləri) çağırana göstərir.
/// </summary>
public sealed record ShiftSwapResult(
    ShiftSwapOutcome Outcome,
    ShiftSwapRequest? Request,
    ShiftChangeResult? Change = null);

// ─────────────────────────── PORTLAR ─────────────────────────── //

/// <summary>Növbə dəyişmə sorğusu bildirişləri (SPEC bölmə 3).</summary>
public interface IShiftSwapNotifier
{
    /// <summary>
    /// Alıcı <c>null</c>-dır: bildiriş <c>can_approve_shift_swap</c> sahiblərinə yayımlanır —
    /// konkret təsdiqləyici sorğu anında məlum deyil.
    /// </summary>
    Task NotifySwapPendingAsync(Guid tenantId, DateOnly targetDate, string reasonAz, CancellationToken ct = default);

    /// <summary>
    /// Qərar işçiyə çatdırılır. Rədd halında <paramref name="isCritical"/> <c>true</c>-dur
    /// (e-poçt fallback-ı) — işçi həmin gün işə çıxmalı olduğunu MÜTLƏQ bilməlidir.
    /// </summary>
    Task NotifySwapDecidedAsync(
        Guid tenantId, Guid employeeId, bool approved, DateOnly targetDate,
        string? decisionReason, bool isCritical, CancellationToken ct = default);
}

/// <summary>
/// Feature Toggle oxu portu (<c>feature_toggles</c>). Modul söndürülübsə YENİ sorğu yaranmır;
/// mövcud gözləyən sorğular öz axınını tamamlayır (bölmə 3 retroaktiv təsir qaydası).
/// </summary>
public interface IFeatureModuleToggles
{
    Task<bool> IsEnabledAsync(TenantScope tenantScope, string moduleKey, CancellationToken ct = default);
}
