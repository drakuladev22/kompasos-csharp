using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.AnnualLeave;

/// <summary>
/// SPEC Faza 4 — İllik məzuniyyət axını (Python <c>annual_leave.py</c> kompakt köçürməsi).
/// <para>
/// <b>Vacib qayda sırası (yarış həlli):</b>
/// <list type="number">
///   <item><see cref="EnsureDecidable"/> — self-approval + terminallıq yoxlaması</item>
///   <item><see cref="IAnnualLeaveRepository.ConsumeBalanceAsync"/> — şərti UPDATE (yarış qapağı)</item>
///   <item>Aqreqat mutasiyası (<c>Approve</c>/<c>ApproveAsSickLeave</c>)</item>
///   <item>Save + Dispatch + Audit</item>
/// </list>
/// Balans azaltması aqreqat mutasiyasından ƏVVƏLdir: yaddaşdakı obyekt «təsdiqlənmiş»,
/// bazadakı balans isə «azaldılmayıb» qalmasın deyə (Python-dakı ensure_decidable şərhi).
/// </para>
/// <para>
/// <b>Batch D — Wave 11 D4 StoreScope integration:</b> hər 5 mutating metod
/// <see cref="StoreScope"/> və işçinin bağlı olduğu <c>employeeStoreId</c> qəbul edir.
/// <see cref="AnnualLeaveRequest"/> aqreqatı <c>StoreId</c> daşımır (annual leave HR-mərkəzli,
/// tenant-səviyyəli record-dur) — buna görə employeeStoreId method arg kimi ötürülür və
/// employee directory-dən oxunur. Store Manager (<see cref="StoreScope.ForStores"/>) öz
/// mağazasının işçilərinin illik məzuniyyətini idarə edə bilər (bax
/// <c>TENANT_ISOLATION_ANALYSIS.md</c> D4); HR_Admin (<see cref="StoreScope.AllStores"/>)
/// tenant içində hər hansı işçinin. Uyğunsuzluqda <see cref="StoreScopeViolationException"/>
/// fail-closed atılır və nə balans azaldılır, nə aqreqat yaradılır.
/// </para>
/// <para>
/// <b>Niyə <c>employeeStoreId</c> aqreqata əlavə edilmir:</b> annual leave record-u illik
/// dövr üçün açılır — işçi mağazasını il ərzində dəyişə bilər (transfer). Aqreqata dondurulmuş
/// storeId indi doğru olar, 6 ay sonra transfer-dən sonra isə həqiqətdən qopar. Method arg
/// isə cari authorization qərarını cari mağaza ilə əlaqələndirir (temporal ayrılıq).
/// </para>
/// </summary>
public sealed class AnnualLeaveUseCase
{
    private readonly IAnnualLeaveRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly AnnualLeaveEntitlementService _entitlements;

    /// <param name="entitlements">
    /// FAZA 6 / Y-28 — MƏCBURİ asiliıq (opsional deyil). Əvvəllər təsdiqlənən gün sayı
    /// çağırandan gəlirdi və heç yerdə yoxlanmırdı; indi tarix aralığından hesablanır.
    /// Opsional etmək DI-da unudulan qeydiyyatı səssizcə köhnə (yoxlamasız) davranışa
    /// qaytarardı — məcburi parametr onu KOMPİLYASIYA xətasına çevirir.
    /// </param>
    public AnnualLeaveUseCase(
        IAnnualLeaveRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        AnnualLeaveEntitlementService entitlements)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _entitlements = entitlements ?? throw new ArgumentNullException(nameof(entitlements));
    }


    /// <summary>
    /// MAĞAZA SƏRHƏDİ — filialsız (şəbəkə səviyyəli) işçi AYRICA haldır.
    ///
    /// <para>
    /// <b>Nə sınmışdı.</b> <see cref="StoreScope.Assert(Guid, string)"/> QƏSDƏN
    /// <see cref="ArgumentException"/> atır ki, çağıran <c>store_id</c>-ni doldurmağı
    /// unutmasın. CEO, HR və Admin isə heç bir filiala bağlı DEYİL — orada
    /// <see cref="Guid.Empty"/> «unudulub» yox, DOĞRU dəyərdir. Nəticədə həmin rollar
    /// öz məzuniyyətini istəyə bilmirdi. Sahibin qərarı (2026-09-22):
    /// <b>«məzuniyyəti HR təsdiqləməlidir»</b> — yəni sorğu verilə bilməlidir, qərar isə
    /// onsuz da HR-dadır.
    /// </para>
    ///
    /// <para>
    /// <b>Qapı zəifləmir:</b> filialsız işçinin sorğusuna yalnız bütün filiallara icazəsi
    /// olan aktor toxuna bilər. Mağazaya bağlı rol (Mağaza Meneceri, Kamera Nəzarətçisi)
    /// burada <see cref="StoreScopeViolationException"/> alır — fail-closed davranış
    /// dəyişmir. Eyni naxış <c>FaceEnrollmentUseCase.CheckStoreBoundaryAsync</c>-dədir.
    /// </para>
    /// </summary>
    private static void AssertLeaveStoreBoundary(
        StoreScope actorStoreScope, Guid employeeStoreId, string operation)
    {
        if (employeeStoreId != Guid.Empty)
        {
            actorStoreScope.Assert(employeeStoreId, operation);
            return;
        }

        actorStoreScope.AssertAllStores(operation);
    }

    // ─────────────────────────── SORĞU YARADILIŞI ─────────────────────────── //

    public async Task<AnnualLeaveResult> SubmitAsync(
        StoreScope actorStoreScope, Guid employeeStoreId,
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 11 D4 scope check — Store Manager öz mağazasının işçisi üçün sorğu
        // yarada bilər (self-service kioska da öz mağazasına bağlıdır); başqa mağazanın
        // işçisi üçün sorğu qadağandır. Fail-closed: assertion throw edir və heç bir
        // overlap sorğusu, aqreqat və ya balans əməliyyatı görməzdən əvvəl.
        AssertLeaveStoreBoundary(actorStoreScope, employeeStoreId, "annual.submit");

        return await SubmitInternalAsync(tenantId, employeeId, startDate, endDate, ct).ConfigureAwait(false);
    }

    // ─── Wave 11 D4 backwards-compat: köhnə imza mağaza ID daşımır — birbaşa daxili
    // yola gedir (audit trail "root fallback" kimi oxunur). Yeni çağırılar StoreScope
    // overload-una köçürülməlidir.
    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — annual leave mağaza sərhədi assertion tələb olunur.")]
    public Task<AnnualLeaveResult> SubmitAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        return SubmitInternalAsync(tenantId, employeeId, startDate, endDate, ct);
    }

    private async Task<AnnualLeaveResult> SubmitInternalAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        // Aynı tarixlərdə üst-üstə düşən təsdiqlənmiş məzuniyyət varmı.
        var overlap = await _repo.FindOverlappingApprovedAsync(
            tenantId, employeeId, startDate, endDate, ct).ConfigureAwait(false);
        if (overlap is not null)
        {
            await _audit.WriteAsync("annual.submit.overlap", employeeId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.OverlapsApproved, overlap);
        }

        // Eyni tarixlərə HƏLƏ QƏRAR GÖZLƏYƏN sorğu varsa ikincisi yaradılmır (canlı QA, 2026-09-28:
        // qa.satici 02–03.11-i iki dəfə göndərdi, ikisi də HR növbəsinə düşdü). Kəsişən, amma
        // fərqli aralıq da rədd olunur — HR iki kəsişən sorğunu ayrı-ayrı təsdiqləsəydi eyni
        // günlər balansdan İKİ DƏFƏ silinərdi.
        var pending = await _repo.FindOverlappingPendingAsync(
            tenantId, employeeId, startDate, endDate, ct).ConfigureAwait(false);
        if (pending is not null)
        {
            await _audit.WriteAsync("annual.submit.overlap_pending", employeeId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.OverlapsPending, pending);
        }

        AnnualLeaveRequest request;
        try
        {
            request = new AnnualLeaveRequest(
                requestId: Guid.NewGuid(),
                tenantId: tenantId, employeeId: employeeId,
                startDate: startDate, endDate: endDate,
                createdAt: now);
        }
        catch (InvalidOperationException)
        {
            // endDate < startDate
            await _audit.WriteAsync("annual.submit.invalid_range", employeeId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidRange, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.submit.pending", employeeId, scope, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    // ─────────────────────────── APPROVE ─────────────────────────── //

    /// <summary>Təsdiqləyir və balansdan gün çıxarır. Sıra kritikdir — balansa toxunmadan öncə
    /// <see cref="AnnualLeaveRequest.EnsureDecidable"/> keçir; balans azaldıqdan SONRA aqreqat mutasiya edilir.</summary>
    public async Task<AnnualLeaveResult> ApproveAsync(
        StoreScope actorStoreScope, Guid employeeStoreId,
        Guid tenantId, Guid requestId, Guid approverId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        AssertLeaveStoreBoundary(actorStoreScope, employeeStoreId, "annual.approve");
        return await ApproveInternalAsync(tenantId, requestId, approverId, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Təsdiq + HR-in ƏL İLƏ təyin etdiyi gün sayı (yarım gün, qismən istifadə və s.).
    /// <para>
    /// <b><paramref name="deductedDays"/> aralığın izah etdiyindən ÇOX ola BİLMƏZ.</b> Əvvəllər
    /// bu rəqəm heç yerdə yoxlanmırdı — UI-dan gələn səhv (və ya qəsdən böyüdülmüş) dəyər
    /// işçinin balansını istənilən qədər boşalda bilərdi. Çox olsa əməliyyat SƏSSİZCƏ
    /// kiçildilmir, <see cref="AnnualLeaveOutcome.DeductionExceedsRange"/> ilə RƏDD edilir:
    /// səssiz kiçiltmə HR-ə «təsdiqlədim» deyib fərqli rəqəm yazardı.
    /// </para>
    /// </summary>
    public async Task<AnnualLeaveResult> ApproveAsync(
        StoreScope actorStoreScope, Guid employeeStoreId,
        Guid tenantId, Guid requestId, Guid approverId, decimal deductedDays,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Balans şərti UPDATE-dan ƏVVƏL scope check — HR_Admin AllStores keçir, Store Manager
        // yalnız öz mağazasının işçisini təsdiq edə bilər. Fail-closed: balans azalması ya
        // aqreqat mutasiyası baş vermir.
        AssertLeaveStoreBoundary(actorStoreScope, employeeStoreId, "annual.approve");

        return await ApproveInternalAsync(tenantId, requestId, approverId, deductedDays, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — annual leave mağaza sərhədi assertion tələb olunur.")]
    public Task<AnnualLeaveResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId, decimal deductedDays,
        CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        return ApproveInternalAsync(tenantId, requestId, approverId, deductedDays, ct);
    }

    /// <param name="deductedDays">
    /// <c>null</c> — sorğunun tarix aralığından HESABLA (adi yol).
    /// Dəyər — HR-in əl ilə verdiyi say; aralığın izah etdiyindən çox olsa RƏDD edilir.
    /// </param>
    private async Task<AnnualLeaveResult> ApproveInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, decimal? deductedDays,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        try
        {
            request.EnsureDecidable(approverId);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.approve.invalid_state_or_self", approverId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        // Balans azaltması — şərti UPDATE. Balans kifayət etmirsə heç bir sətir dəyişmir.
        // FAZA 6 / Y-28 — ÇIXILACAQ GÜN SAYI. Aralığın izah etdiyi maksimum HƏMİŞƏ
        // hesablanır; əl ilə verilmiş dəyər yalnız ondan ƏSKİK ola bilər (yarım gün,
        // qismən istifadə). Çox olsa səssiz kiçiltmə ƏVƏZİNƏ rədd edilir.
        var maxDeductible = await _entitlements
            .CountDeductibleDaysAsync(scope, request.EmployeeId, request.StartDate, request.EndDate, ct)
            .ConfigureAwait(false);

        decimal effectiveDays;
        if (deductedDays is null)
        {
            effectiveDays = maxDeductible;
        }
        else if (deductedDays.Value < 0m || deductedDays.Value > maxDeductible)
        {
            await _audit.WriteAsync(
                $"annual.approve.deduction_out_of_range:{deductedDays.Value}/{maxDeductible}",
                approverId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.DeductionExceedsRange, request);
        }
        else
        {
            effectiveDays = deductedDays.Value;
        }

        if (effectiveDays > 0m)
        {
            var ok = await _repo.ConsumeBalanceAsync(
                tenantId, request.EmployeeId, request.StartDate.Year, effectiveDays, ct)
                .ConfigureAwait(false);
            if (!ok)
            {
                await _audit.WriteAsync("annual.approve.balance_insufficient", approverId, scope, ct).ConfigureAwait(false);
                return new AnnualLeaveResult(AnnualLeaveOutcome.InsufficientBalance, request);
            }
        }

        try
        {
            request.Approve(approverId, now, effectiveDays);
        }
        catch (InvalidOperationException)
        {
            await CompensateConsumedBalanceAsync(
                tenantId, scope, approverId, request, effectiveDays, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        // ŞƏRTİ KEÇİD — yarışın həqiqi qapağı. `SaveAsync` şərtsiz upsert olduğu üçün iki
        // paralel təsdiq eyni sorğunu iki dəfə qərarlaşdıra bilirdi və hər ikisi balansdan
        // gün silirdi. İndi yalnız BİRİ `PendingApproval → Approved` keçidini tutur; uduzan
        // tərəf öz sildiyi günləri geri qaytarır.
        var claimed = await _repo.TryMarkDecidedAsync(
            tenantId, request, Domain.AnnualLeave.AnnualLeaveStatus.PendingApproval, ct)
            .ConfigureAwait(false);
        if (!claimed)
        {
            await CompensateConsumedBalanceAsync(
                tenantId, scope, approverId, request, effectiveDays, ct).ConfigureAwait(false);
            await _audit.WriteAsync("annual.approve.race_lost", approverId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }
        // Senior review #18 fix: audit dispatch-dən ƏVVƏL yazılır. Əvvəllər dispatch
        // throw etsə audit atlanırdı — "onay olub, izi yoxdur" compliance boşluğu.
        // İndi audit save-dən dərhal sonra yazılır; dispatch handler xətası audit-i
        // pozmur (bax `InProcessDomainEventDispatcher` #34 fix — handler exception log-a düşür).
        await _audit.WriteAsync("annual.approve.granted", approverId, scope, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    /// <summary>
    /// Silinmiş balansı geri qaytarır — həm domen qadağası, həm YARIŞ uduzma halında.
    ///
    /// <para>
    /// Senior review #17: <c>RestoreBalance</c> uğursuz olsa balans «consumed» qalır. Üç
    /// cəhd + eksponensial gözləmə; hamısı sınsa audit-də ayrıca hadisə yazılır
    /// (<c>annual.approve.balance_leak</c>) ki, admin onu ƏL İLƏ düzəldə bilsin — cari
    /// <c>IAuditLog</c> müqaviləsi CRITICAL səviyyəni daşımır.
    /// </para>
    /// </summary>
    private async Task CompensateConsumedBalanceAsync(
        Guid tenantId, TenantScope scope, Guid approverId,
        Domain.AnnualLeave.AnnualLeaveRequest request, decimal effectiveDays, CancellationToken ct)
    {
        if (effectiveDays <= 0m) return;

        var restored = false;
        for (int attempt = 1; attempt <= 3 && !restored; attempt++)
        {
            try
            {
                await _repo.RestoreBalanceAsync(
                    tenantId, request.EmployeeId, request.StartDate.Year, effectiveDays, ct)
                    .ConfigureAwait(false);
                restored = true;
            }
            catch
            {
                if (attempt < 3)
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct).ConfigureAwait(false);
            }
        }

        if (!restored)
        {
            await _audit.WriteAsync(
                $"annual.approve.balance_leak:{effectiveDays}days", approverId, scope, ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>HR-5: xəstəlik icazəsi — balansdan gün ÇIXMIR, sənəd istinadı məcburidir.</summary>
    public async Task<AnnualLeaveResult> ApproveAsSickLeaveAsync(
        StoreScope actorStoreScope, Guid employeeStoreId,
        Guid tenantId, Guid requestId, Guid approverId, string documentReference,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        AssertLeaveStoreBoundary(actorStoreScope, employeeStoreId, "annual.sick");
        return await ApproveAsSickLeaveInternalAsync(tenantId, requestId, approverId, documentReference, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — annual leave mağaza sərhədi assertion tələb olunur.")]
    public Task<AnnualLeaveResult> ApproveAsSickLeaveAsync(
        Guid tenantId, Guid requestId, Guid approverId, string documentReference,
        CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        return ApproveAsSickLeaveInternalAsync(tenantId, requestId, approverId, documentReference, ct);
    }

    private async Task<AnnualLeaveResult> ApproveAsSickLeaveInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, string documentReference,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        try
        {
            request.ApproveAsSickLeave(approverId, now, documentReference);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.sick.invalid", approverId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.sick.approved", approverId, scope, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    // ─────────────────────────── REJECT ─────────────────────────── //

    public async Task<AnnualLeaveResult> RejectAsync(
        StoreScope actorStoreScope, Guid employeeStoreId,
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        AssertLeaveStoreBoundary(actorStoreScope, employeeStoreId, "annual.reject");
        return await RejectInternalAsync(tenantId, requestId, approverId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — annual leave mağaza sərhədi assertion tələb olunur.")]
    public Task<AnnualLeaveResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        return RejectInternalAsync(tenantId, requestId, approverId, reason, ct);
    }

    private async Task<AnnualLeaveResult> RejectInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        try { request.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.reject.invalid", approverId, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.reject.done", approverId, scope, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    // ─────────────────────────── CANCEL (BAŞLAMAMIŞ) ─────────────────────────── //

    public async Task<AnnualLeaveResult> CancelApprovedAsync(
        StoreScope actorStoreScope, Guid employeeStoreId,
        Guid tenantId, Guid requestId, Guid cancelledBy, string reason, DateOnly today,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        AssertLeaveStoreBoundary(actorStoreScope, employeeStoreId, "annual.cancel");
        return await CancelApprovedInternalAsync(tenantId, requestId, cancelledBy, reason, today, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — annual leave mağaza sərhədi assertion tələb olunur.")]
    public Task<AnnualLeaveResult> CancelApprovedAsync(
        Guid tenantId, Guid requestId, Guid cancelledBy, string reason, DateOnly today,
        CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        return CancelApprovedInternalAsync(tenantId, requestId, cancelledBy, reason, today, ct);
    }

    private async Task<AnnualLeaveResult> CancelApprovedInternalAsync(
        Guid tenantId, Guid requestId, Guid cancelledBy, string reason, DateOnly today,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        decimal restored;
        try { restored = request.CancelApproved(cancelledBy, now, reason, today); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.cancel.invalid", cancelledBy, scope, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        if (restored > 0m)
            await _repo.RestoreBalanceAsync(tenantId, request.EmployeeId, request.StartDate.Year, restored, ct)
                .ConfigureAwait(false);
        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.cancel.done", cancelledBy, scope, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }
}

public enum AnnualLeaveOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidRange = 3,
    OverlapsApproved = 4,
    InvalidState = 5,
    InsufficientBalance = 6,

    /// <summary>
    /// FAZA 6 / Y-28 — əl ilə verilmiş gün sayı sorğu aralığının izah etdiyindən ÇOXdur
    /// (və ya mənfidir). Balansa TOXUNULMUR.
    /// </summary>
    DeductionExceedsRange = 7,

    /// <summary>Bu tarixlərlə kəsişən, hələ qərar gözləyən sorğu artıq var — ikincisi yaradılmadı.</summary>
    OverlapsPending = 8,
}

public sealed record AnnualLeaveResult(AnnualLeaveOutcome Outcome, AnnualLeaveRequest? Request);
