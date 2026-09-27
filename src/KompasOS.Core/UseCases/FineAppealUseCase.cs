using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;   // TimeTrustLevel
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// K-18 — SPEC bölmə 4 ETİRAZ MEXANİZMİ (Python <c>fine_appeal</c> axınının portu).
///
/// <para>
/// <b>Niyə yaradıldı:</b> <see cref="FineAppeal"/> aqreqatı və <see cref="Fine.MarkAppealOpened"/>
/// domendə hazır idi, lakin heç kim onları çağırmırdı. Nəticə zəncirvari idi:
/// <c>Fine.HasOpenAppeal</c> daim <c>false</c> → <see cref="Fine.IsExportable"/>-in M-6
/// dördüncü şərti ÖLÜ KOD → <b>işçi etiraz edə bilmədən cərimə 72-ci saatda avtomatik
/// premiyadan tutulurdu</b>. Bu use case həmin zənciri işə salan yeganə giriş nöqtəsidir.
/// </para>
///
/// <para>
/// <b>İCAZƏ QAPILARI BURADADIR, UI-da YOX</b> (CLAUDE.md): ekranı yan keçən hər çağırış
/// eyni qapıdan keçir.
/// <list type="bullet">
/// <item><b>Göndərmə</b> (<see cref="SubmitAsync"/>) — icazə FLAG-i tələb etmir, çünki bu,
/// işçinin ÖZ cəriməsinə aid şəxsi hüququdur (SPEC: «işçi hər cərimə/override-a qarşı 72 saat
/// ərzində etiraz göndərə bilər»). Qapı SAHİBLİKdir: <c>fine.EmployeeId == employeeId</c>.
/// Başqasının cəriməsinə etiraz FAIL-CLOSED rədd olunur.</item>
/// <item><b>Qərar</b> (<see cref="ApproveAsync"/>/<see cref="RejectAsync"/>) —
/// <see cref="Permission.CanApproveLeaveAppeal"/> (Root/CEO/Admin/HR_Admin).
/// Store Manager və Satıcı bu flag-i daşımır.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>VƏZİFƏ AYRILIĞI:</b> «öz etirazına özü qərar verə bilməz» qaydası domendədir
/// (<see cref="FineAppeal.Approve"/>/<see cref="FineAppeal.Reject"/>) — burada təkrarlanmır,
/// çünki iki mənbə vaxtla ayrıla bilər.
/// </para>
///
/// <para>
/// <b>Yeni DDL YOXDUR:</b> <c>kompasos.fine_appeals</c> canlı sxemdə mövcuddur
/// (<c>fine_id</c> UNIQUE, <c>reason</c> ≥ 10 simvol CHECK, <c>new_amount &gt;= 0</c> CHECK).
/// Domen qaydaları həmin CHECK-lərlə üst-üstə düşür — DB rədd etməzdən ƏVVƏL izahlı
/// mesajla dayanırıq.
/// </para>
/// </summary>
public sealed class FineAppealUseCase
{
    private readonly IFineRepository _fines;
    private readonly IFineAppealRepository _appeals;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly ISystemLimits? _limits;

    public FineAppealUseCase(
        IFineRepository fines,
        IFineAppealRepository appeals,
        IPermissionService permissions,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog audit,
        ISystemLimits? limits = null)
    {
        _fines = fines ?? throw new ArgumentNullException(nameof(fines));
        _appeals = appeals ?? throw new ArgumentNullException(nameof(appeals));
        // MƏCBURİ: opsional olsaydı qoşulmamış qurulma fail-open olardı — yəni icazəsiz
        // aktor pul cəriməsini ləğv edə bilərdi.
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _limits = limits;
    }

    // ═════════════════════════ İŞÇİ TƏRƏFİ — etirazı AÇAN axın ═════════════════════════

    /// <summary>
    /// İşçi öz cəriməsinə etiraz göndərir. Uğurlu halda cərimə MÜBAHİSƏLİ olur
    /// (<see cref="Fine.MarkAppealOpened"/>) və qərar verilənə qədər ixraca DÜŞMÜR.
    /// </summary>
    /// <param name="employeeId">Etirazı GÖNDƏRƏN işçi — cərimənin sahibi olmalıdır.</param>
    /// <param name="reason">Minimum <see cref="FineAppeal.MinAppealReasonLength"/> simvol
    /// (DB CHECK ilə eyni).</param>
    /// <param name="documentReference">Opsional sənəd istinadı (UX-4 Drive formatı).</param>
    public async Task<FineAppealSubmission> SubmitAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid employeeId,
        Guid fineId,
        string reason,
        string? documentReference = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var scope = TenantScope.Create(tenantId);

        var now = await RequireTrustedNowAsync(scope, employeeId, "submit", ct).ConfigureAwait(false);
        var fine = await LoadFineAsync(scope, tenantId, fineId, ct).ConfigureAwait(false);

        // Mağaza sərhədi — defense-in-depth (cərimə yükləndikdən sonra, çünki store_id
        // yalnız aqreqatdadır).
        actorStoreScope.Assert(fine.StoreId, "fine.appeal.submit");

        // ─── QAPI 1: SAHİBLİK. Bu, icazə flag-i deyil — şəxsi hüquqdur. ───
        if (fine.EmployeeId != employeeId)
        {
            await _audit.WriteAsync($"fine.appeal.submit.denied:not_owner:{fineId}", employeeId, scope, ct)
                .ConfigureAwait(false);
            throw new UnauthorizedAccessException(
                "Bu cərimə sizə aid deyil — yalnız cərimənin sahibi etiraz göndərə bilər.");
        }

        // ─── QAPI 2: cərimə İŞÇİYƏ GÖRÜNÜRMÜ. PENDING_REVIEW sətri hələ icmaldadır və
        // ümumiyyətlə silinə bilər; mövcud olmayan cəriməyə etiraz mənasızdır. ───
        if (!fine.IsVisibleToEmployee)
        {
            await _audit.WriteAsync($"fine.appeal.submit.rejected:not_visible:{fineId}", employeeId, scope, ct)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                "Bu cərimə hələ nəşr olunmayıb (Aylıq İcmaldadır) — etiraz pəncərəsi açılmayıb.");
        }

        // ─── QAPI 3: 72 saatlıq pəncərə. `published_at`-dan hesablanır (Fine.cs başlığı). ───
        if (!fine.IsAppealWindowOpen(now))
        {
            await _audit.WriteAsync($"fine.appeal.submit.rejected:window_closed:{fineId}", employeeId, scope, ct)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                "Etiraz müddəti bitib — bu cəriməyə artıq etiraz göndərilə bilməz.");
        }

        // ─── QAPI 4: təkrar etiraz. `fine_appeals.fine_id` DB-də UNIQUE-dir; burada
        // izahlı mesajla dayanırıq ki, istifadəçi xam constraint xətası görməsin. ───
        var existing = await _appeals.GetByFineAsync(scope, fineId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            await _audit.WriteAsync($"fine.appeal.submit.rejected:duplicate:{fineId}", employeeId, scope, ct)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                existing.Status.IsDecided()
                    ? "Bu cəriməyə artıq etiraz göndərilib və qərar alıb."
                    : "Bu cəriməyə artıq etiraz göndərilib — cavab gözlənilir.");
        }

        var appeal = new FineAppeal(
            appealId: Guid.NewGuid(),
            tenantId: tenantId,
            fineId: fineId,
            employeeId: employeeId,
            reason: reason,
            createdAt: now,
            documentReference: documentReference);

        await _appeals.SaveAsync(scope, appeal, ct).ConfigureAwait(false);

        // K-18 nüvəsi: BU çağırış əvvəl heç yerdə yox idi. `HasOpenAppeal` `Fine.IsExportable`-in
        // dördüncü şərtidir — onsuz cərimə pəncərə bağlanan kimi ixraca düşürdü.
        //
        // Cərimə DB-yə YENİDƏN YAZILMIR: `has_open_appeal` saxlanılan sütun DEYİL,
        // `fine_appeals.status` üzərindən EXISTS ilə hesablanır (bax `SupabaseFineRepository`).
        // Yazsaydıq eyni fakt üçün ikinci mənbə yaradardıq.
        fine.MarkAppealOpened();

        await _events.DispatchAllAsync(appeal.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.appeal.submitted:{appeal.Id}:fine={fineId}", employeeId, scope, ct)
            .ConfigureAwait(false);

        return new FineAppealSubmission(appeal, fine);
    }

    /// <summary>Etiraz pəncərəsinin tenant parametri — ekranda «N saat qaldı» üçün.
    /// Qüsurlu (≤0) dəyər SPEC defoltuna düşür: sıfır pəncərə etiraz hüququnu silərdi.</summary>
    public async Task<int> ResolveAppealWindowHoursAsync(TenantScope scope, CancellationToken ct = default)
    {
        if (_limits is null) return Fine.DefaultAppealWindowHours;
        try
        {
            var hours = await _limits.GetIntAsync(scope, SystemLimitKey.FineAppealWindowHours, ct)
                .ConfigureAwait(false);
            return hours > 0 ? hours : Fine.DefaultAppealWindowHours;
        }
        catch (Exception)
        {
            // Parametr oxunmadı — pəncərəni SIFIRLAMIRIQ, SPEC defoltuna düşürük.
            return Fine.DefaultAppealWindowHours;
        }
    }

    // ═════════════════════════ HR TƏRƏFİ — qərar axını ═════════════════════════

    /// <summary>HR-ın baxış növbəsi (PENDING + EXPIRED).</summary>
    public async Task<IReadOnlyList<FineAppeal>> ListUndecidedAsync(
        Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireDecisionPermissionAsync(scope, actorId, "list", ct).ConfigureAwait(false);
        return await _appeals.ListUndecidedAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Etiraz QƏBUL edildi — cərimə ləğv (<paramref name="newAmount"/> boş/sıfır) və ya
    /// AZALDILIR. Orijinal qeyd silinmir (dəyişməzlik qaydası).
    /// </summary>
    public async Task<FineAppealDecision> ApproveAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid appealId, string note,
        Money? newAmount = null,
        CancellationToken ct = default)
        => await DecideAsync(actorStoreScope, tenantId, actorId, appealId, note, approve: true, newAmount, ct)
            .ConfigureAwait(false);

    /// <summary>Etiraz RƏDD edildi — cərimə olduğu kimi qalır, izah məcburidir.</summary>
    public async Task<FineAppealDecision> RejectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid appealId, string note,
        CancellationToken ct = default)
        => await DecideAsync(actorStoreScope, tenantId, actorId, appealId, note, approve: false, null, ct)
            .ConfigureAwait(false);

    /// <summary>
    /// Ortaq qərar axını. Sıra QƏSDƏN belədir: <b>əvvəl cərimə, sonra etiraz</b>.
    /// <para>
    /// Cərimə dəyişikliyi (<see cref="Fine.Reverse"/>) uğursuz olarsa etiraz PENDING qalır və
    /// HR təkrar cəhd edə bilir. Tərs sıra olsaydı etiraz «qərar alıb» görünər, pul isə yenə
    /// kəsilərdi — bu, iki addımlı axında edilə biləcək ƏN PİS səhvdir.
    /// </para>
    /// </summary>
    private async Task<FineAppealDecision> DecideAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid appealId, string note,
        bool approve, Money? newAmount, CancellationToken ct)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var scope = TenantScope.Create(tenantId);
        var op = approve ? "approve" : "reject";

        await RequireDecisionPermissionAsync(scope, actorId, op, ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, op, ct).ConfigureAwait(false);

        var appeal = await _appeals.GetByIdAsync(scope, appealId, ct).ConfigureAwait(false);
        if (appeal is null || appeal.TenantId != tenantId)
            throw new InvalidOperationException($"Etiraz tapılmadı: {appealId}");

        var fine = await LoadFineAsync(scope, tenantId, appeal.FineId, ct).ConfigureAwait(false);
        actorStoreScope.Assert(fine.StoreId, $"fine.appeal.{op}");

        var fineWasChanged = false;
        if (approve)
        {
            // Cərimə YALNIZ nəşr olunmuş haldan ləğv edilə bilər (domen qaydası). Artıq
            // ləğv/azaldılmış cərimədə etiraz qərarı YENƏ yazılır — sətri «qərarsız»
            // qoymaq onu əbədi ixrac kilidində saxlayardı.
            if (fine.Status is FineStatus.Published)
            {
                fine.Reverse(actorId, now, note, appeal.Id, newAmount);
                fineWasChanged = true;
            }

            appeal.Approve(actorId, now, note, newAmount);
        }
        else
        {
            appeal.Reject(actorId, now, note);
        }

        // Cərimə YALNIZ faktiki dəyişdisə yazılır — dəyişməyən aqreqatı yazmaq
        // `updated_at` möhürünü mənasız yerə tərpədərdi.
        if (fineWasChanged)
            await _fines.SaveAsync(scope, fine, ct).ConfigureAwait(false);

        // Mübahisə bağlandı — `has_open_appeal` artıq `false` (DB-də `fine_appeals.status`
        // üzərindən avtomatik törənir; aqreqatda əl ilə eyni vəziyyətə gətirilir ki,
        // çağıranın əlindəki obyekt DB ilə eyni şeyi desin).
        fine.MarkAppealDecided();

        await _appeals.SaveAsync(scope, appeal, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        // Etirazın öz qərar hadisəsi — HƏR İKİ yazıdan sonra (işçiyə «rədd edildi» bildirişi
        // yalnız qərar faktiki saxlanandan sonra getsin).
        await _events.DispatchAllAsync(appeal.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.appeal.{op}d:{appeal.Id}:fine={fine.Id}", actorId, scope, ct)
            .ConfigureAwait(false);

        return new FineAppealDecision(appeal, fine);
    }

    // ═════════════════════════ köməkçilər ═════════════════════════

    private async Task RequireDecisionPermissionAsync(
        TenantScope scope, Guid actorId, string action, CancellationToken ct)
    {
        if (await _permissions
                .HasPermissionAsync(scope, actorId, Permission.CanApproveLeaveAppeal, ct)
                .ConfigureAwait(false))
            return;

        await _audit.WriteAsync($"fine.appeal.{action}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            "«can_approve_leave_appeal» icazəsi yoxdur — etiraza qərar verilə bilməz.");
    }

    private async Task<DateTimeOffset> RequireTrustedNowAsync(
        TenantScope scope, Guid actorId, string action, CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"fine.appeal.{action}.untrusted_clock", actorId, scope, ct)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                "Server saatı təsdiqlənməyib — etiraz pəncərəsi hesablana bilmir, əməliyyat dayandırıldı.");
        }
        return now;
    }

    /// <summary><see cref="IFineRepository.GetByIdAsync"/> tenant süzgəci aparmır —
    /// çarpaz-tenant sızmanın qarşısı BURADA alınır (FineReviewUseCase ilə eyni naxış).</summary>
    private async Task<Fine> LoadFineAsync(TenantScope scope, Guid tenantId, Guid fineId, CancellationToken ct)
    {
        var fine = await _fines.GetByIdAsync(scope, fineId, ct).ConfigureAwait(false);
        if (fine is null || fine.TenantId != tenantId)
            throw new InvalidOperationException($"Cərimə tapılmadı: {fineId}");
        return fine;
    }
}

/// <summary>Göndərilmiş etiraz + onun MÜBAHİSƏLİ etdiyi cərimə.</summary>
public sealed record FineAppealSubmission(FineAppeal Appeal, Fine Fine);

/// <summary>Etiraz qərarı + qərardan sonrakı cərimə (ləğv/azaldılmış ola bilər).</summary>
public sealed record FineAppealDecision(FineAppeal Appeal, Fine Fine);
