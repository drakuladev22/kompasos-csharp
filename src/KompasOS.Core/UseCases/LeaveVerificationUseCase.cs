using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;   // IServerClock, IAuditLog, TimeTrustLevel, FineIssuanceUseCase
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Leaves;

// TimeTrustLevel Domain.Attendance-də, IServerClock/IAuditLog/IDomainEventDispatcher
// UseCases və Interfaces namespace-lərində — using-lər yuxarıda.
// Ayrı namespace-i seçdik ki, KompasOS.Core.UseCases.LeaveRequest DTO ilə
// Domain.Leaves.LeaveRequest aqreqatı arasında ambigüousluq olmasın (naming toqquşması).

/// <summary>
/// SPEC bölmə 1, 4 — 3-STEP LEAVE VERIFICATION use case (Python <c>leave_verification.py</c>
/// 1218 sətrin nüvə köçürməsi).
/// <para>
/// <b>SAGA QAYDASI (bölmə 1):</b> STEP 3 çox-aqreqatlı əməliyyatdır (leave + fine + audit).
/// Zəncir Python <c>leave_verification.verify_return</c> ilə eyni sıradadır:
/// <c>update_status</c> → <c>create_fine</c> → <c>write_audit</c>, hadisələr isə YALNIZ
/// zəncir tam bitdikdən sonra yayılır. Cərimə addımı uğursuz olarsa birinci addım
/// <see cref="LeaveRequest.RevertVerification"/> ilə KOMPENSASİYA olunur
/// (Python <c>undo_update_status</c>) və <c>leave.step3.fine_failed</c> auditə düşür;
/// kompensasiyanın özü də uğursuz olarsa sətir <c>leave.step3.pending_reconciliation</c>
/// kimi işarələnir. İstisna heç bir halda UDULMUR.
/// </para>
/// <para>
/// <b>NTP QAYDASI (bölmə 2):</b> saat sürüşməsi 60 saniyəni keçirsə vaxt-kritik əməliyyatlar
/// bloklanır — <see cref="IServerClock"/>-un <see cref="TimeTrustLevel.Untrusted"/> cavabı.
/// </para>
/// <para>
/// <b>M-3 CƏRİMƏ BAZASI:</b> Gecikmə <c>actual_return_time</c>-dan hesablanır — operator klikinə
/// görə YOX. Zəncir <c>LeaveRequest.ResolvedReturnTime</c>-dədir.
/// </para>
/// </summary>
public sealed class LeaveVerificationUseCase
{
    private readonly ILeaveRequestRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly FineIssuanceUseCase _fines;
    private readonly ISystemLimits _limits;

    /// <param name="fines">STEP 3-ün cərimə addımı. <b>Məcburi asılılıqdır</b> (opsional
    /// <c>null</c> DEYİL): söndürülə bilən asılılıq "cərimə niyə yaranmadı?" sualını
    /// konfiqurasiya səhvi ilə iş qaydası arasında ayırd edilməz edərdi. Pul cəriməsinin
    /// söndürülməsi Root parametridir (<see cref="SystemLimitKey.DelayFineRatePerMinute"/> = 0),
    /// DI qurğusu deyil.</param>
    /// <param name="limits">Gecikmə dərəcəsi (BR-002) və etiraz pəncərəsi Root parametrləri.</param>
    private readonly IPermissionService _permissions;
    private readonly ILeaveQuotaReader _quotas;
    private readonly ICatalogRepository _catalog;

    /// <param name="quotas">
    /// Y-24/Y-25 — gündəlik fasilə sayğacı, aylıq icazə cəmi və filialın saat qurşağı.
    /// MƏCBURİDİR: nullable olsaydı, qoşulmayan qurulma sükutla LİMİTSİZ işləyərdi —
    /// yəni Root-un təyin etdiyi hədd səssizcə qüvvədən düşərdi.
    /// </param>
    public LeaveVerificationUseCase(
        ILeaveRequestRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        FineIssuanceUseCase fines, ISystemLimits limits,
        IPermissionService permissions,
        ILeaveQuotaReader quotas,
        ICatalogRepository catalog)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _fines = fines ?? throw new ArgumentNullException(nameof(fines));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        // MƏCBURİ (nullable deyil): opsional olsaydı, qoşulmayan qurulma sükutla
        // fail-open olardı — yəni icazəsiz operator PUL kəsintisi yarada bilərdi.
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _quotas = quotas ?? throw new ArgumentNullException(nameof(quotas));
        // Eyni səbəb: güzəşt müddəti KATALOQDAN oxunur. Opsional olsaydı, kataloq
        // qoşulmayan qurulma yenidən çağıranın verdiyi rəqəmə qayıdardı — yəni
        // işçi öz cərimə güzəştini özü təyin edərdi (aşağıdakı `OpenLeaveAsync` şərhi).
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>
    /// Python <c>_require_camera_permission</c> portu (leave_verification.py:1016).
    /// <para>
    /// <b>Niyə lazımdır:</b> C# tərəfdə STEP 3 heç bir runtime icazə yoxlaması etmirdi —
    /// <c>can_verify_returns</c> / <c>can_override_return_time</c> flag-ləri bütün production
    /// kodunda SIFIR dəfə yoxlanılırdı. <see cref="PermissionGuard"/> yalnız flag-in KİMƏ
    /// VERİLƏ biləcəyini qoruyur (Store Manager kamera-only flag tuta bilmir), amma
    /// əməliyyat ANINDA flag-in olub-olmadığı yoxlanmırdı. Bu yol indi cərimə (pul kəsintisi)
    /// yaratdığı üçün qapı məcburidir.
    /// </para>
    /// <para>
    /// <b>Timeout qaydası (bölmə 4):</b> 45 dəqiqədən sonra icazə <c>TimeoutEscalated</c>
    /// olduqda HR_Admin/CEO Kamera Operatoru ƏVƏZİNƏ təsdiq edə bilər — həmin halda kamera
    /// flag-i deyil, <c>can_approve_dual_control_override</c> kifayətdir. O flag anti-fraud
    /// qaydasına görə onsuz da Store Manager/Seller-ə verilə bilmir, yəni dual-control
    /// təbəqələnməsi qorunur.
    /// </para>
    /// </summary>
    private async Task<bool> HasCameraPermissionAsync(
        TenantScope scope, Guid operatorId, Permission flag, bool allowTimeoutOverride, CancellationToken ct)
    {
        var key = PermissionCatalog.DbKey(flag);
        if (await _permissions.HasPermissionAsync(scope, operatorId, key, ct).ConfigureAwait(false))
            return true;

        if (allowTimeoutOverride)
        {
            var dualKey = PermissionCatalog.DbKey(Permission.CanApproveDualControlOverride);
            if (await _permissions.HasPermissionAsync(scope, operatorId, dualKey, ct).ConfigureAwait(false))
                return true;
        }

        return false;
    }

    /// <summary>
    /// K-19 — <see cref="LeaveAllowancePolicy"/>-ni Root parametrlərindən qurur.
    /// <para>
    /// Parametr oxunuşu uğursuz olarsa siyasət DEFOLTA (İcazə Növünün müddəti) düşür,
    /// <c>NONE</c>-a YOX: oxu xətası bütün işçilərin güzəştini sıfırlayıb onlara dərhal
    /// cərimə yazmamalıdır.
    /// </para>
    /// </summary>
    private async Task<LeaveAllowancePolicy> ResolveAllowancePolicyAsync(
        TenantScope scope, CancellationToken ct)
    {
        var rawSource = await _limits
            .GetStringAsync(scope, SystemLimitKey.LeaveAllowanceSource, ct).ConfigureAwait(false);
        var rawFixed = await _limits
            .GetStringAsync(scope, SystemLimitKey.LeaveAllowanceFixedMinutes, ct).ConfigureAwait(false);

        return LeaveAllowancePolicy.FromRaw(rawSource, rawFixed);
    }

    /// <summary>
    /// Seçilmiş İcazə Növünün SERVER tərəfdən oxunan müddəti — <see cref="LeaveAllowancePolicy.Resolve"/>-un
    /// <c>leaveTypeMinutes</c> arqumenti məhz bu olmalıdır.
    ///
    /// <para>
    /// <b>Niyə burada oxunur, çağıranda yox:</b> çağıran kiosk ekranıdır və orada aktor
    /// işçinin ÖZÜDÜR. İşçinin göndərdiyi hər hansı rəqəmə etibar etmək «güzəşti özün seç»
    /// deməkdir. Növ id-si də işçidən gəlir, LAKİN o, yalnız KATALOQ sətrini seçir —
    /// müddəti kataloq deyir.
    /// </para>
    /// <para>
    /// <b>Növ yoxdursa/deaktivdirsə nə olur:</b> güzəşt SIFIRLANMIR, tenant-ın
    /// <c>LUNCH_BREAK_DURATION_MINUTES</c> ROOT parametrinə düşür. Sıfır qaytarmaq
    /// kataloqu doldurmayan HR-in səhvini İŞÇİNİN cəriməsinə çevirərdi; Root parametri isə
    /// yenə də SERVER tərəfdədir, yəni «çağırana etibar etmə» zəmanəti pozulmur.
    /// Hər iki hal audit-ə yazılır, sükutla udulmur.
    /// </para>
    /// </summary>
    private async Task<int?> ResolveLeaveTypeMinutesAsync(
        TenantScope scope, Guid employeeId, Guid? leaveTypeId, CancellationToken ct)
    {
        if (leaveTypeId is Guid typeId)
        {
            var type = await _catalog.GetLeaveTypeAsync(scope, typeId, ct).ConfigureAwait(false);

            // Tenant sərhədi: başqa tenant-ın kataloq sətri ilə güzəşt alınmır.
            if (type is not null && type.IsActive && type.TenantId == scope.TenantId)
                return type.DefaultDurationMinutes;

            await _audit.WriteAsync("leave.step1.leave_type_unavailable", employeeId, scope, ct)
                .ConfigureAwait(false);
        }

        return await _limits
            .GetIntAsync(scope, SystemLimitKey.LunchBreakDurationMinutes, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Y-23 — tenant-ın cüt-nəzarət həddi. <b>TƏK oxu nöqtəsi:</b> həm
    /// <see cref="VerifyReturnInternalAsync"/> (təsdiq ekranındakı açıq-vaxt qısayolu), həm
    /// <see cref="ApplyOverrideAsync"/> («Vaxtı Əllə Təyin Et») buradan keçir.
    /// <para>
    /// Əvvəl yalnız ikinci yol parametri oxuyurdu, birinci yol isə aqreqatdakı sabit 30-la
    /// müqayisə edirdi. Root həddi 10 dəqiqəyə endirəndə eyni 12 dəqiqəlik düzəliş bir
    /// ekrandan ikinci təsdiqə düşür, digərindən isə dərhal qüvvəyə minib cəriməni
    /// azaldırdı — yəni dual-control ekran seçimi ilə yan keçilirdi.
    /// </para>
    /// </summary>
    private async Task<int> ResolveDualControlThresholdAsync(TenantScope scope, CancellationToken ct)
    {
        var raw = await _limits
            .GetIntAsync(scope, SystemLimitKey.DualControlThresholdMinutes, ct)
            .ConfigureAwait(false);
        return Domain.Leaves.LeaveRequest.NormalizeDualControlThreshold(raw);
    }

    // ─────────────────────────── STEP 1 ─────────────────────────── //

    /// <summary>
    /// STEP 1 — [İcazə İstəyirəm]. Yalnız 🟢 Mağazada statusundan; işçinin AÇIQ icazəsi olmamalıdır.
    ///
    /// <para>
    /// <b>Güzəşt müddəti çağırandan QƏBUL EDİLMİR (anti-fraud).</b> Əvvəl imzada
    /// <c>int allowanceMinutes</c> var idi və kiosk ekranı onu işçinin ÖZÜNÜN yazdığı
    /// rəqəmlə doldururdu: «Neçə dəqiqəlik icazə istəyirsiniz?». Güzəşt isə cərimə
    /// düsturunun («max(0, gecikmə) × 2 + istənilən») birbaşa pul komponentidir — yəni
    /// işçi 300 yazmaqla özünü 5 saatlıq cəriməsizlik zolağına salırdı və audit sətri
    /// tamamilə normal görünürdü. İndi mənbə YALNIZ İcazə Növünün kataloq sətridir;
    /// növü isə HR_Admin idarə edir.
    /// </para>
    /// <para>
    /// <b>Növ seçilməyibsə güzəşt 0-dır</b> (<c>LEAVE_TYPE</c> mənbəyi altında): «növün
    /// müddəti» yoxdursa uydurulmur. Bu, fail-closed qərardır — əks halda hər növsüz
    /// sorğu yenidən çağıranın rəqəminə qayıdardı.
    /// </para>
    /// </summary>
    public async Task<LeaveOpenResult> OpenLeaveAsync(
        Guid tenantId, Guid employeeId, Guid storeId, bool employeeIsInStore,
        Guid? leaveTypeId = null,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.step1.untrusted_clock", employeeId, scope, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        // İşçinin AÇIQ icazəsi varmı — təkrarlanma bloklanır (LeaveStatus.IsOpen()).
        var existing = await _repo.GetOpenForEmployeeAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            await _audit.WriteAsync("leave.step1.already_open", employeeId, scope, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.AlreadyOpen, existing);
        }

        // K-19: güzəşt müddəti çağıranın verdiyi rəqəm DEYİL, Root siyasətinin həmin rəqəm
        // üzərində verdiyi qərardır. Əvvəl `allowanceMinutes` birbaşa aqreqata gedirdi və
        // `LEAVE_ALLOWANCE_SOURCE` / `LEAVE_ALLOWANCE_FIXED_MINUTES` parametrləri HEÇ VAXT
        // oxunmurdu — sahibkar «güzəşt yoxdur» seçsə belə İcazə Növünün müddəti tətbiq
        // olunurdu. Bu, cərimə düsturundakı «istənilən» həddidir, yəni birbaşa pul məsələsi.
        var allowancePolicy = await ResolveAllowancePolicyAsync(scope, ct).ConfigureAwait(false);
        var catalogMinutes = await ResolveLeaveTypeMinutesAsync(scope, employeeId, leaveTypeId, ct)
            .ConfigureAwait(false);
        var effectiveAllowance = allowancePolicy.Resolve(catalogMinutes);

        // ── Y-24 / Y-25 — KVOTA QAPISI ────────────────────────────────────────
        // Yoxlama aqreqat yaradılmazdan ƏVVƏLdir: sətri yaradıb sonra rədd etsək,
        // `SaveAsync`-ə çatmasa belə hadisə toplanar və audit izi «açıldı» deyərdi.
        var quota = await CheckQuotaAsync(
            scope, employeeId, storeId, leaveTypeId, effectiveAllowance, serverTime, ct)
            .ConfigureAwait(false);

        // Yalnız «kvota FAKTI oxunmadı» halı bloklayır (fail-closed). Gündəlik/aylıq
        // HƏDD aşılması isə SPEC-ə görə (10843 / 10908 / 11530) BLOKLAMIR — xəbərdarlıq
        // edir və STEP 1 davam edir. Əvvəl hər ikisi sətri tamamilə rədd edirdi; nəticədə
        // sayğac da artmırdı, yəni hədd bir dəfə dolandan sonra ölçmə tamamilə dayanırdı.
        if (quota.Outcome != LeaveVerificationOutcome.Ok)
            return new LeaveOpenResult(
                quota.Outcome, null, LeaveQuotaWarning.None,
                quota.CooldownRemainingMinutes, quota.CooldownRule);

        KompasOS.Core.Domain.Leaves.LeaveRequest request;
        try
        {
            request = KompasOS.Core.Domain.Leaves.LeaveRequest.Open(
                requestId: Guid.NewGuid(),
                tenantId: tenantId, employeeId: employeeId, storeId: storeId,
                requestedTime: serverTime, employeeIsInStore: employeeIsInStore,
                leaveTypeId: leaveTypeId, allowanceMinutes: effectiveAllowance,
                ntpVerified: trust == TimeTrustLevel.ServerVerified);
        }
        catch (InvalidOperationException)
        {
            // Aqreqat qadağası (məs. Mağazada deyil) — sükutla susdurulmur.
            await _audit.WriteAsync("leave.step1.not_in_store", employeeId, scope, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.NotInStore, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);

        // Y-24: sayğac icazə YAZILDIQDAN sonra artırılır. Əvvəl artırsaydıq və `SaveAsync`
        // sınsaydı, işçi heç vaxt götürmədiyi fasiləni «istifadə etmiş» sayılardı.
        // Sayğac yazısı özü sınsa icazə GERİ ALINMIR — o, artıq faktdır; hal loglanır və
        // növbəti yoxlamada sayğac bir addım geridə qalır (fasilə itirməkdənsə bir dəfə
        // artıq icazə vermək daha az zərərlidir).
        if (quota.BreakKind != Domain.Leaves.BreakKind.None)
        {
            try
            {
                await _quotas.RecordBreakStartedAsync(
                    scope, employeeId, quota.UsageDate, quota.BreakKind, serverTime, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                await _audit.WriteAsync("leave.step1.break_counter_failed", employeeId, scope, ct)
                    .ConfigureAwait(false);
            }
        }

        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step1.opened", employeeId, scope, ct).ConfigureAwait(false);
        return new LeaveOpenResult(LeaveVerificationOutcome.Ok, request, quota.Warning);
    }

    /// <summary>
    /// Y-24 / Y-25 — açılış kvotasının yoxlanması.
    ///
    /// <para>
    /// <b>Fail-CLOSED, lakin yalnız KVOTA sualında:</b> sayğac/cəm oxuna bilmirsə icazə
    /// AÇILMIR (<see cref="LeaveVerificationOutcome.QuotaUnavailable"/>). Əks halda şəbəkə
    /// kəsintisi Root-un qoyduğu hər həddi müvəqqəti qüvvədən salardı — və məhz kəsinti
    /// anında limitsiz fasilə mümkün olardı.
    /// </para>
    /// <para>
    /// <b>Hədd TƏYİN EDİLMƏYİBSƏ (0) yoxlama YOXDUR</b> — bax
    /// <see cref="Domain.Leaves.LeaveQuotaPolicy"/>: sıfır «qadağan» deyil, «hədd yoxdur».
    /// </para>
    /// <para>
    /// <b>Hədd aşılması BLOKLAMIR (SPEC 10843 / 10908 / 11530).</b> Parametr sətirlərində
    /// açıq yazılıb: «aşılma BLOKLAMIR, xəbərdarlıq edir». Əvvəl hər iki hədd sorğunu
    /// tamamilə rədd edirdi — və rədd sayğacın artmasının da qarşısını alırdı, yəni hədd
    /// bir dəfə dolandan sonra sistem daha heç nə saymırdı. İndi sətir HƏR HALDA yaradılır,
    /// sayğac artır, çağıran isə xəbərdarlığı <see cref="LeaveOpenResult.Warning"/>-dən görür.
    /// </para>
    /// </summary>
    private async Task<QuotaDecision> CheckQuotaAsync(
        TenantScope scope, Guid employeeId, Guid storeId, Guid? leaveTypeId,
        int requestedMinutes, DateTimeOffset serverTime, CancellationToken ct)
    {
        try
        {
            // Növ ƏN BAŞDA həll olunur: soyuma qapısı hər fasilə növü üçün AYRI hədd
            // işlədir (nahar çayı bloklamır və əksinə), yəni qərardan əvvəl növü
            // bilmək məcburidir. Aşağıdakı gündəlik sayğac da eyni dəyəri işlədir.
            var kind = leaveTypeId is Guid typeId
                ? await _quotas.GetBreakKindAsync(scope, typeId, ct).ConfigureAwait(false)
                : Domain.Leaves.BreakKind.None;

            // ── SOYUMA QAPISI — BLOKLAYIR ──
            //
            // Üç hədd: ümumi (BREAK_COOLDOWN_MINUTES, bütün icazələr arasında döşəmə) +
            // növün öz həddi (LUNCH_/TEA_BREAK_COOLDOWN_MINUTES). Qərar
            // `LeaveQuotaPolicy.EvaluateCooldown`-dadır — niyə İKİ qat olduğu orada
            // izah olunub (tək növ üzrə saysaydıq, nahar↔çay növbələşməsi yan keçərdi).
            //
            // Qurşaq/aylıq cəm oxunuşundan ƏVVƏLdir: rədd ediləcək sorğu üçün onları
            // oxumağın mənası yoxdur. Vaxt mənbəyi `serverTime`-dır (IServerClock) —
            // klient saatı deyil, yəni terminalın saatını dəyişməklə qapı açılmır (TIME-1).
            //
            // Gündəlik say və aylıq həddən FƏRQİ: onlar aşılanda yalnız xəbərdarlıq edir
            // (SPEC 10843 / 10908 / 11530), bu isə icazəni açmır — soyumanın yeganə işi
            // növbəti çıxışı gecikdirməkdir, xəbərdarlığa çevrilsəydi mənasız olardı.
            var cooldownLimits = new Domain.Leaves.BreakCooldownLimits(
                AnyLeaveMinutes: await _limits
                    .GetIntAsync(scope, SystemLimitKey.BreakCooldownMinutes, ct).ConfigureAwait(false),
                LunchMinutes: await _limits
                    .GetIntAsync(scope, SystemLimitKey.LunchBreakCooldownMinutes, ct).ConfigureAwait(false),
                TeaMinutes: await _limits
                    .GetIntAsync(scope, SystemLimitKey.TeaBreakCooldownMinutes, ct).ConfigureAwait(false));

            // Hər üç hədd söndürülübsə sonuncu qayıdışları ÜMUMİYYƏTLƏ oxumuruq —
            // nəticəsi işlənməyəcək sorğu hər icazə açılışına əlavə gediş-gəliş olardı.
            if (cooldownLimits != default)
            {
                var windows = await _quotas
                    .GetLastLeaveEndsAsync(scope, employeeId, ct).ConfigureAwait(false);
                var cooldown = Domain.Leaves.LeaveQuotaPolicy
                    .EvaluateCooldown(kind, cooldownLimits, windows, serverTime);
                if (cooldown.IsBlocked)
                {
                    await _audit.WriteAsync("leave.step1.cooldown_active", employeeId, scope, ct)
                        .ConfigureAwait(false);
                    return new QuotaDecision(
                        LeaveVerificationOutcome.CooldownActive,
                        Domain.Leaves.BreakKind.None,
                        DateOnly.FromDateTime(serverTime.UtcDateTime),
                        LeaveQuotaWarning.None,
                        cooldown.RemainingMinutes,
                        cooldown.BlockingRule);
                }
            }

            // Yerli gün — Y-26. UTC günü işlətsəydik, gecə yarısından sonrakı fasilə
            // əvvəlki günün sayğacına düşərdi (Bakı UTC+4).
            var tzId = await _quotas.GetStoreTimeZoneAsync(scope, storeId, ct).ConfigureAwait(false);
            var tz = Domain.Attendance.WorkDateResolver.TimeZoneFor(tzId ?? string.Empty);
            var usageDate = Domain.Attendance.WorkDateResolver.Resolve(serverTime, tz);

            var warning = LeaveQuotaWarning.None;

            // ── Y-25: aylıq dəqiqə həddi (XƏBƏRDARLIQ) ──
            var monthlyLimit = await _limits
                .GetIntAsync(scope, SystemLimitKey.MonthlyLeaveMinutesLimit, ct).ConfigureAwait(false);
            if (monthlyLimit > 0)
            {
                // Ay pəncərəsi ETİKETLƏ EYNİ təqvimdə qurulur — hər ikisi `tz`-dən.
                // Ofset ayın öz başlanğıcına görə alınır ki, yay/qış keçidi olan
                // qurşaqlarda sərhəd bir saat sürüşməsin.
                var startLocal = new DateTime(usageDate.Year, usageDate.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
                var endLocal = startLocal.AddMonths(1);
                var monthStartUtc = new DateTimeOffset(startLocal, tz.GetUtcOffset(startLocal)).ToUniversalTime();
                var monthEndUtc = new DateTimeOffset(endLocal, tz.GetUtcOffset(endLocal)).ToUniversalTime();

                var used = await _quotas
                    .GetMonthlyUsedMinutesAsync(scope, employeeId, monthStartUtc, monthEndUtc, ct)
                    .ConfigureAwait(false);
                if (Domain.Leaves.LeaveQuotaPolicy.WouldExceedMonthlyLimit(monthlyLimit, used, requestedMinutes))
                {
                    await _audit.WriteAsync("leave.step1.monthly_limit_exceeded", employeeId, scope, ct)
                        .ConfigureAwait(false);
                    warning = LeaveQuotaWarning.MonthlyLimitExceeded;
                }
            }

            // ── Y-24: gündəlik fasilə sayı (XƏBƏRDARLIQ) ──
            // `kind` yuxarıda — soyuma qapısı üçün — onsuz da həll olunub.
            if (kind != Domain.Leaves.BreakKind.None)
            {
                var dailyLimit = await _limits.GetIntAsync(scope, DailyCountKey(kind), ct).ConfigureAwait(false);
                if (dailyLimit > 0)
                {
                    var usedToday = await _quotas
                        .GetBreaksStartedAsync(scope, employeeId, usageDate, kind, ct).ConfigureAwait(false);
                    if (Domain.Leaves.LeaveQuotaPolicy.IsDailyBreakLimitReached(dailyLimit, usedToday))
                    {
                        await _audit.WriteAsync("leave.step1.break_limit_exceeded", employeeId, scope, ct)
                            .ConfigureAwait(false);
                        // Gündəlik hədd aylıq həddi ÜSTƏLƏYİR: ikisi eyni anda aşılsa da
                        // işçiyə daha konkret olan gündəlik xəbərdarlıq göstərilir.
                        warning = LeaveQuotaWarning.BreakLimitExceeded;
                    }
                }
            }

            return new QuotaDecision(LeaveVerificationOutcome.Ok, kind, usageDate, warning);
        }
        catch (Exception)
        {
            await _audit.WriteAsync("leave.step1.quota_unavailable", employeeId, scope, ct)
                .ConfigureAwait(false);
            return new QuotaDecision(
                LeaveVerificationOutcome.QuotaUnavailable,
                Domain.Leaves.BreakKind.None,
                DateOnly.FromDateTime(serverTime.UtcDateTime),
                LeaveQuotaWarning.None);
        }
    }

    private static SystemLimitKey DailyCountKey(Domain.Leaves.BreakKind kind) => kind switch
    {
        Domain.Leaves.BreakKind.Lunch => SystemLimitKey.LunchBreakDailyCount,
        Domain.Leaves.BreakKind.Tea => SystemLimitKey.TeaBreakDailyCount,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Fasilə növü deyil."),
    };

    /// <summary>Kvota qərarı + sayğac üçün kontekst (növ, yerli gün) + xəbərdarlıq.</summary>
    private readonly record struct QuotaDecision(
        LeaveVerificationOutcome Outcome,
        Domain.Leaves.BreakKind BreakKind,
        DateOnly UsageDate,
        LeaveQuotaWarning Warning,
        int CooldownRemainingMinutes = 0,
        Domain.Leaves.BreakKind CooldownRule = Domain.Leaves.BreakKind.None);

    /// <summary>
    /// İşçinin ÖZ açıq icazəsi (varsa) — «Şəxsi kabinet» fasilə ekranını bərpa etmək üçün.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> fasilə ekranı yaddaşda yaşayır. Proqram fasilə vaxtı bağlanıb
    /// açılsa və ya sessiya hərəkətsizlikdən bitsə, işçi yenidən girəndə ekran YOX olardı,
    /// icazə isə bazada 🔵 qalardı — yəni qayıdışı qeyd etməyin yolu itərdi. Açıq sətir
    /// buradan oxunur və ekran eyni geri sayımla yenidən açılır.
    /// </para>
    ///
    /// <para>
    /// <b>İcazə yoxlaması YOXDUR:</b> işçi yalnız ÖZ sətrini oxuyur (<paramref name="employeeId"/>
    /// çağıranın aktorudur) — heç bir qərar və ya yazı yoxdur.
    /// </para>
    /// </summary>
    public Task<KompasOS.Core.Domain.Leaves.LeaveRequest?> GetOwnOpenLeaveAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
        => _repo.GetOpenForEmployeeAsync(tenantId, employeeId, ct);

    // ─────────────────────────── STEP 2 ─────────────────────────── //

    /// <summary>STEP 2 — [Mən Qayıtdım]. Yalnız 🔵 halından. NTP-yə qarşı yoxlanılmış vaxtla möhürlənir.</summary>
    public async Task<LeaveOpenResult> ClaimReturnAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.step2.untrusted_clock", employeeId, scope, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        var request = await _repo.GetOpenForEmployeeForUpdateAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (request is null)
        {
            await _audit.WriteAsync("leave.step2.no_open", employeeId, scope, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.NotFound, null);
        }
        try
        {
            request.ClaimReturn(serverTime);
        }
        catch (InvalidOperationException)
        {
            // Status Outside deyilsə və ya vaxt sorğudan əvvəldirsə.
            await _audit.WriteAsync("leave.step2.invalid_state", employeeId, scope, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step2.claimed", employeeId, scope, ct).ConfigureAwait(false);
        return new LeaveOpenResult(LeaveVerificationOutcome.Ok, request);
    }

    // ─────────────────────────── STEP 3A ─────────────────────────── //

    /// <summary>STEP 3A — [Təsdiqlə]. M-3: cərimə bazası
    /// <see cref="LeaveRequest.ResolvedReturnTime"/>-dən oxunur — operator klik anına GÖRƏ YOX.
    /// <para>
    /// <b>Batch D — Wave 11 D4 StoreScope integration:</b> <see cref="StoreScope"/> və
    /// icazə sətrinin bağlı olduğu <paramref name="leaveStoreId"/> qəbul edir. Camera Operator
    /// SingleStore-da fiziki kioskun mağazasından kənar qayıdışı verify edə bilməz; başqa
    /// mağazanı verify etməyə cəhd <see cref="StoreScopeViolationException"/> fail-closed atır.
    /// HR_Admin (AllStores) tenant içində hər mağazanı verify edə bilər. Method arg — defense-in-depth
    /// qatı: aqreqatın öz <c>StoreId</c>-si onsuz da yüklənəcək, amma UI-dan gələn dəyər ayrıca
    /// yoxlanır (mismatch → repo yüklənməmiş fail).
    /// </para></summary>
    public async Task<LeaveVerifyResult> VerifyReturnAsync(
        StoreScope actorStoreScope,
        Guid leaveStoreId,
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset? explicitActualReturnTime = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 11 D4 scope check — Camera Operator SingleStore, kioskun mağazasından
        // kənar leave verify edə bilməz. Fail-closed: repo/audit çağırılmır.
        actorStoreScope.Assert(leaveStoreId, "leave.step3.verify");

        return await VerifyReturnInternalAsync(actorStoreScope, tenantId, leaveRequestId, operatorId, explicitActualReturnTime, ct).ConfigureAwait(false);
    }

    // ─── Wave 11 D4 backwards-compat: köhnə imza leaveStoreId daşımır — birbaşa daxili
    // yola gedir. Yeni UI çağırıları StoreScope overload-una köçürülməlidir.
    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — leave verify mağaza sərhədi assertion tələb olunur.")]
    public Task<LeaveVerifyResult> VerifyReturnAsync(
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset? explicitActualReturnTime = null,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: TenantScope.Root İSTİFADƏ EDİLMİR — köhnə imza da
        // ÖZ tenant-ının bütün mağazaları kimi davranır. (Əvvəl burada `AllStores(Root)`
        // yaradılıb DƏRHAL atılırdı — ölü kod idi; indi scope faktiki olaraq aşağı ötürülür,
        // çünki cərimə addımı mağaza assertion-u tələb edir.)
        var scope = StoreScope.AllStores(TenantScope.Create(tenantId));
        return VerifyReturnInternalAsync(scope, tenantId, leaveRequestId, operatorId, explicitActualReturnTime, ct);
    }

    private async Task<LeaveVerifyResult> VerifyReturnInternalAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset? explicitActualReturnTime,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var scope = TenantScope.Create(tenantId);

        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.step3.untrusted_clock", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        var request = await _repo.GetByIdAsync(tenantId, leaveRequestId, ct).ConfigureAwait(false);
        if (request is null)
        {
            await _audit.WriteAsync("leave.step3.not_found", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.NotFound, null);
        }

        // Defense-in-depth: assertion yuxarıda UI-dan gələn `leaveStoreId` üzərində aparıldı,
        // burada isə AQREQATIN öz mağazası yoxlanır. İkisi fərqlənə bilər (repo yalnız id ilə
        // oxuyur) — və cərimə məhz aqreqatın mağazasına yazılacaq. Yoxlama MUTASİYADAN ƏVVƏLDİR
        // ki, scope pozuntusu kompensasiya tələb edən yarımçıq hala düşməsin.
        actorStoreScope.Assert(request.StoreId, "leave.step3.verify");

        // ───────────── İCAZƏ QAPISI (Python `_require_camera_permission`) ─────────────
        // Mutasiyadan ƏVVƏL — fail-closed. Timeout eskalasiyasında HR_Admin/CEO
        // kamera operatoru əvəzinə çıxış edə bilir (bölmə 4).
        var allowTimeoutOverride = request.Status == Domain.Leaves.LeaveStatus.TimeoutEscalated;

        if (!await HasCameraPermissionAsync(
                scope, operatorId, Permission.CanVerifyReturns, allowTimeoutOverride, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("leave.step3.permission_denied:can_verify_returns", operatorId, scope, ct)
                .ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.PermissionDenied, null);
        }

        // Açıq vaxt ötürmək MANUAL düzəlişdir və AYRICA flag tələb edir — əks halda
        // yalnız `can_verify_returns` olan operator vaxtı dəyişib cəriməni sıfırlaya bilərdi.
        if (explicitActualReturnTime is not null &&
            !await HasCameraPermissionAsync(
                scope, operatorId, Permission.CanOverrideReturnTime, allowTimeoutOverride, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("leave.step3.permission_denied:can_override_return_time", operatorId, scope, ct)
                .ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.PermissionDenied, null);
        }

        // ───────────────── SAGA addım 1: icazə statusu ───────────────── //
        var previousStatus = request.Status;
        // Y-23: hədd MUTASİYADAN ƏVVƏL oxunur — açıq vaxt yolu «Vaxtı Əllə Təyin Et» ilə
        // EYNİ tenant həddinə tabedir.
        var dualControlThreshold = await ResolveDualControlThresholdAsync(scope, ct).ConfigureAwait(false);
        LeavePenalty penalty;
        try
        {
            penalty = request.VerifyReturn(
                operatorId, serverTime, explicitActualReturnTime, dualControlThreshold);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("leave.step3.invalid_state", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.InvalidState, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);

        // ───────────────── SAGA addım 2: cərimə ───────────────── //
        Fine? fine;
        try
        {
            fine = await IssueDelayFineAsync(actorStoreScope, scope, request, penalty, serverTime, ct)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // KOMPENSASİYA 1 (Python `undo_update_status`): icazə VERIFIED qalmamalıdır.
            var compensated = await TryCompensateVerificationAsync(request, previousStatus, ct).ConfigureAwait(false);

            // KOMPENSASİYA 2 (Python `undo_create_fine`) — ƏVVƏL YOX İDİ.
            // Cərimə addımı ARTIQ kommit olunmuş ola bilər: istisna sətir yazıldıqdan sonra
            // (hadisə yayımı / audit) baş verir. Həmin yetim sətir `PENDING_REVIEW` qalır,
            // Aylıq İcmalda görünür və nəşr olunur — yəni LƏĞV EDİLMİŞ təsdiqə görə işçidən
            // pul kəsilir. Kompensasiya idempotentdir: sətir yoxdursa heç nə etmir.
            var fineCompensated = await TryCompensateFineAsync(
                actorStoreScope, request, operatorId, serverTime, ct).ConfigureAwait(false);

            await _audit.WriteAsync(
                compensated && fineCompensated
                    ? "leave.step3.fine_failed"
                    : "leave.step3.pending_reconciliation",
                operatorId, scope, ct).ConfigureAwait(false);
            // İstisna UDULMUR (CLAUDE.md §5): çağıran qat "təsdiqləndi" cavabı almamalıdır.
            throw;
        }

        // ───────────────── SAGA addım 3: audit + hadisə yayımı ───────────────── //
        // Hadisələr YALNIZ zəncir bitdikdən sonra yayılır — kompensasiya qolunda
        // `RevertVerification` onları onsuz da atıb (AggregateRoot.DiscardEvents).
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            penalty.IsLate ? "leave.step3.verified_late" : "leave.step3.verified_ontime", operatorId, scope, ct).ConfigureAwait(false);
        return new LeaveVerifyResult(LeaveVerificationOutcome.Ok, penalty, fine);
    }

    /// <summary>
    /// SAGA addım 2 — gecikmə cəriməsi (Python <c>step_create_fine</c>).
    /// <para>
    /// <b>M-3:</b> məbləğ ARTIQ hesablanmış <paramref name="penalty"/>-dən götürülür —
    /// yenidən hesablanmır, yəni baza təsdiqlənmiş FAKTİKİ qayıdış vaxtıdır, operatorun
    /// klik anı deyil.
    /// </para>
    /// <para>
    /// <b>BR-002:</b> dərəcə təyin edilməyibsə (<see cref="LatenessFinePolicy.IsConfigured"/> = false,
    /// defolt) pul cəriməsi YARANMIR — gecikmə yalnız dəqiqə kimi aylıq limitdən çıxılır.
    /// Bu, Python davranışının eynidir; "cərimə yaranmadı" səssiz nasazlıq DEYİL, Root qərarıdır.
    /// </para>
    /// <para>
    /// <b>BUG FIX — HADİSƏ TAVANI TƏTBİQ OLUNMURDU:</b> əvvəl burada
    /// <c>DelayFinePolicy.FromRate(rate)</c> çağırılırdı və o, YALNIZ dərəcəni bilirdi.
    /// Root Control-dakı <c>DELAY_FINE_MAX_PER_INCIDENT</c> parametri isə heç kim tərəfindən
    /// oxunmurdu — yəni operator tavan təyin etdiyini düşünürdü, praktikada 8 saatlıq
    /// gecikmə tavansız çarpılıb nəhəng məbləğ verirdi. İndi hər iki parametr
    /// <see cref="LatenessFinePolicy"/> vasitəsilə oxunur (işə gecikmə axını ilə EYNİ tip —
    /// iki gecikmə növü üçün iki ayrı hesablama məntiqi saxlamaq həmin fərqin yenidən
    /// yaranmasına şərait yaradırdı).
    /// </para>
    /// </summary>
    private async Task<Fine?> IssueDelayFineAsync(
        StoreScope actorStoreScope, TenantScope scope,
        KompasOS.Core.Domain.Leaves.LeaveRequest request, LeavePenalty penalty,
        DateTimeOffset verifiedAt, CancellationToken ct)
    {
        if (!penalty.IsLate) return null;

        var rate = await _limits.GetDecimalAsync(scope, SystemLimitKey.DelayFineRatePerMinute, ct).ConfigureAwait(false);
        var cap = await _limits.GetDecimalAsync(scope, SystemLimitKey.DelayFineMaxPerIncident, ct).ConfigureAwait(false);
        var amount = LatenessFinePolicy
            .From(LatenessKind.BreakReturn, rate, cap)
            .AmountFor(penalty.DelayMinutes);
        if (amount.IsZero) return null;

        // Etiraz pəncərəsi tenant parametridir; qüsurlu (≤0) dəyər 72 saatlıq SPEC defoltuna
        // düşür — sıfır pəncərə işçinin etiraz hüququnu tamamilə silərdi (CLAUDE.md: 72 saat).
        var appealWindowHours = await _limits.GetIntAsync(scope, SystemLimitKey.FineAppealWindowHours, ct).ConfigureAwait(false);
        if (appealWindowHours <= 0) appealWindowHours = Fine.DefaultAppealWindowHours;

        return await _fines.IssueAutoDelayAsync(
            actorStoreScope,
            tenantId: request.TenantId,
            employeeId: request.EmployeeId,
            storeId: request.StoreId,
            leaveRequestId: request.Id,
            amount: amount,
            // Determinist açar: təkrar cəhd / ikiqat klik İKİNCİ cərimə yaratmır.
            idempotencyKey: FineIssuanceUseCase.AutoDelayIdempotencyKey(request.TenantId, request.Id),
            appealWindowHours: appealWindowHours,
            issuedAt: verifiedAt,
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Kompensasiya cəhdi. Uğurlu olsa icazə yenidən 🟡/⚠️ olur və operator təkrar cəhd edə bilir.
    /// <para>
    /// Kompensasiyanın ÖZ istisnası udulur və <c>false</c> qaytarılır — çünki bu nöqtədə
    /// ORİJİNAL səbəb (cərimə nasazlığı) daha vacibdir və o, çağıran tərəfə ötürülür.
    /// Uğursuz kompensasiya sükutla itmir: çağıran tərəf <c>leave.step3.pending_reconciliation</c>
    /// audit sətrini yazır (SPEC bölmə 1 — tutarsız hal əl ilə uzlaşdırılmalıdır).
    /// </para>
    /// </summary>
    /// <summary>
    /// Yetim AUTO_DELAY cəriməsini ləğv edir. Öz istisnası UDULUR və <c>false</c> qaytarılır —
    /// bu nöqtədə ORİJİNAL səbəb daha vacibdir və o, çağırana ötürülür; uğursuzluq isə
    /// <c>leave.step3.pending_reconciliation</c> audit sətri ilə görünür.
    /// </summary>
    private async Task<bool> TryCompensateFineAsync(
        StoreScope actorStoreScope, KompasOS.Core.Domain.Leaves.LeaveRequest request,
        Guid operatorId, DateTimeOffset at, CancellationToken ct)
    {
        try
        {
            return await _fines.CompensateAutoDelayAsync(
                actorStoreScope, request.TenantId,
                FineIssuanceUseCase.AutoDelayIdempotencyKey(request.TenantId, request.Id),
                operatorId, at, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<bool> TryCompensateVerificationAsync(
        KompasOS.Core.Domain.Leaves.LeaveRequest request,
        KompasOS.Core.Domain.Leaves.LeaveStatus previousStatus, CancellationToken ct)
    {
        try
        {
            request.RevertVerification(previousStatus);
            await _repo.SaveAsync(request, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // [Vaxtı Əllə Təyin Et] — dual-control axını
    //
    // Python `leave_verification.apply_override` / `approve_dual_control` /
    // `reject_dual_control` portu.
    //
    // NİYƏ ZƏRURİDİR: domendə `ApplyManualOverride` / `ApproveOverride` /
    // `RejectOverride` mövcud idi, lakin HEÇ BİR use case onları çağırmırdı —
    // yəni düzgün (ikinci təsdiq tələb edən) vaxt düzəlişi yolu tətbiqdən
    // ƏLÇATAN DEYİLDİ. Operatorlar bunun əvəzinə `VerifyReturn`-un açıq-vaxt
    // qısayolundan istifadə edirdilər və həmin yol dual-control-u yan keçirdi.
    // Qısayol indi hədd-üstü delta üçün bağlandığından, düzgün yol AÇILMALIDIR —
    // əks halda 30+ dəqiqəlik düzəliş ümumiyyətlə mümkün olmazdı.
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// [Vaxtı Əllə Təyin Et]. 30+ dəqiqəlik düzəliş dual-control-a düşür —
    /// <see cref="ManualOverride.IsEffective"/> yalnız ikinci təsdiqdən sonra
    /// <c>true</c> olur, yəni vaxt dərhal qüvvəyə minmir.
    /// </summary>
    public async Task<LeaveVerifyResult> ApplyOverrideAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset overriddenTime, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var scope = TenantScope.Create(tenantId);

        var (systemTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.override.untrusted_clock", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        var request = await _repo.GetByIdAsync(tenantId, leaveRequestId, ct).ConfigureAwait(false);
        if (request is null)
        {
            await _audit.WriteAsync("leave.override.not_found", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.NotFound, null);
        }

        actorStoreScope.Assert(request.StoreId, "leave.override.apply");

        // Python `_require_camera_permission(operator_id, "can_override_return_time", …)`.
        var allowTimeoutOverride = request.Status == Domain.Leaves.LeaveStatus.TimeoutEscalated;
        if (!await HasCameraPermissionAsync(
                scope, operatorId, Permission.CanOverrideReturnTime, allowTimeoutOverride, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("leave.override.permission_denied", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.PermissionDenied, null);
        }

        try
        {
            var threshold = await ResolveDualControlThresholdAsync(scope, ct).ConfigureAwait(false);

            var over = request.ApplyManualOverride(
                operatorId, overriddenTime, systemTime, reason, threshold);
            await _repo.SaveAsync(request, ct).ConfigureAwait(false);

            await _audit.WriteAsync(
                $"leave.override.applied:delta={over.DeltaMinutes}:dual={over.RequiresDualControl}",
                operatorId, scope, ct).ConfigureAwait(false);

            await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.Ok, null);
        }
        catch (InvalidOperationException)
        {
            // Domen qaydası pozuntusu (gözləyən override, keçmiş/gələcək vaxt, qısa səbəb) —
            // UI-a xam istisna çıxmasın deyə nəticəyə map olunur.
            await _audit.WriteAsync("leave.override.invalid_state", operatorId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.InvalidState, null);
        }
    }

    /// <summary>
    /// Dual-control İKİNCİ təsdiqi. Özünü-təsdiq qadağandır (domen yoxlayır).
    /// Təsdiqdən əvvəl vaxtı keçmiş override bağlanır (Python M-5 qaydası).
    /// </summary>
    public async Task<LeaveVerifyResult> ApproveOverrideAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid leaveRequestId, Guid approverId,
        CancellationToken ct = default)
        => await DecideOverrideAsync(
            actorStoreScope, tenantId, leaveRequestId, approverId, approve: true, reason: null, ct)
            .ConfigureAwait(false);

    /// <summary>
    /// Dual-control İKİNCİ təsdiqinin «yox» cavabı. Səbəb MƏCBURİDİR.
    /// Python qeydi: təsdiqləmək və rədd etmək eyni səlahiyyətin iki üzüdür —
    /// ayrı flag «təsdiqləyə bilirsən, imtina edə bilmirsən» kimi mənasız hal yaradardı.
    /// </summary>
    public async Task<LeaveVerifyResult> RejectOverrideAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid leaveRequestId, Guid approverId, string reason,
        CancellationToken ct = default)
        => await DecideOverrideAsync(
            actorStoreScope, tenantId, leaveRequestId, approverId, approve: false, reason, ct)
            .ConfigureAwait(false);

    private async Task<LeaveVerifyResult> DecideOverrideAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid leaveRequestId, Guid approverId,
        bool approve, string? reason, CancellationToken ct)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var scope = TenantScope.Create(tenantId);
        var op = approve ? "approve" : "reject";

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"leave.override.{op}.untrusted_clock", approverId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        var request = await _repo.GetByIdAsync(tenantId, leaveRequestId, ct).ConfigureAwait(false);
        if (request is null)
        {
            await _audit.WriteAsync($"leave.override.{op}.not_found", approverId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.NotFound, null);
        }

        actorStoreScope.Assert(request.StoreId, $"leave.override.{op}");

        // Təsdiqçi kamera-only `can_approve_dual_control_override` flag-ini daşımalıdır.
        // Bu flag anti-fraud qaydasına görə Store Manager/Seller-ə verilə bilmir, yəni
        // dual-control təbəqələnməsi qorunur.
        if (!await HasCameraPermissionAsync(
                scope, approverId, Permission.CanApproveDualControlOverride,
                allowTimeoutOverride: false, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync($"leave.override.{op}.permission_denied", approverId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.PermissionDenied, null);
        }

        try
        {
            // M-5: TIMEOUT ƏVVƏLCƏ yoxlanılır — planlaşdırılmış iş saatda bir dəfə işləyir,
            // təsdiqçi isə düyməni istənilən an basa bilər. Yalnız iş vaxtı yoxlansaydı,
            // iki icra arasındakı pəncərədə müddəti bitmiş override təsdiqlənərdi.
            // Normallaşdırma MƏCBURİDİR: `SupabaseSystemLimits` parse xətasında 0 qaytarır,
            // 0 taymaut isə hər gözləyən düzəlişi təsdiq anında «müddəti bitdi» kimi ləğv
            // edərdi — yəni bir korlanmış konfiqurasiya sətri dual-control yolunu tamamilə
            // öldürərdi. Eyni naxış: `NormalizeDualControlThreshold`, `FINE_APPEAL_WINDOW_HOURS`.
            var timeout = Domain.Leaves.LeaveRequest.NormalizeDualControlApprovalTimeout(
                await _limits
                    .GetIntAsync(scope, SystemLimitKey.DualControlApprovalTimeoutMinutes, ct)
                    .ConfigureAwait(false));
            if (request.ExpireOverride(now, timeout))
            {
                await _repo.SaveAsync(request, ct).ConfigureAwait(false);
                await _audit.WriteAsync("leave.override.expired", approverId, scope, ct).ConfigureAwait(false);
            }

            if (approve) request.ApproveOverride(approverId, now);
            else request.RejectOverride(approverId, now, reason ?? string.Empty);

            await _repo.SaveAsync(request, ct).ConfigureAwait(false);
            await _audit.WriteAsync($"leave.override.{op}d", approverId, scope, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.Ok, null);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync($"leave.override.{op}.invalid_state", approverId, scope, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.InvalidState, null);
        }
    }
}

public enum LeaveVerificationOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    AlreadyOpen = 2,
    NotInStore = 3,
    NotFound = 4,
    InvalidState = 5,
    /// <summary>
    /// Operatorun <c>can_verify_returns</c> (və ya açıq vaxt üçün
    /// <c>can_override_return_time</c>) səlahiyyəti yoxdur — Python
    /// <c>OperationNotPermittedError</c> qarşılığı. Fail-closed: heç bir mutasiya
    /// baş verməyib, cərimə yaradılmayıb.
    /// </summary>
    PermissionDenied = 6,

    // 7 və 8 nömrələri QƏSDƏN boşdur: `BreakLimitReached` və `MonthlyLimitReached` burada
    // BLOKLAYICI nəticə kimi mövcud idi və SPEC-in «aşılma bloklamır» qaydasını pozurdu.
    // Eyni hallar indi `LeaveQuotaWarning`-dədir. Nömrələr təkrar işlədilmir ki, köhnə
    // log/telemetriya sətirləri yeni məna ilə qarışmasın.

    /// <summary>
    /// Kvota faktları (sayğac / aylıq cəm / filial qurşağı) OXUNA BİLMƏDİ — icazə
    /// açılmır (fail-closed). Sükutla buraxsaydıq, şəbəkə kəsintisi anında bütün
    /// hədlər qüvvədən düşərdi.
    /// </summary>
    QuotaUnavailable = 9,

    /// <summary>
    /// Sonuncu qayıdışdan bəri <c>BREAK_COOLDOWN_MINUTES</c> dolmayıb — icazə AÇILMIR.
    ///
    /// <para>
    /// <b>Niyə bu hədd BLOKLAYIR, gündəlik say isə yox:</b> say və aylıq dəqiqə keçmişə
    /// baxan mühasibat hədləridir (SPEC 10843 / 10908 / 11530 — «aşılma bloklamır»).
    /// Soyuma isə davranış qapısıdır: onun yeganə işi növbəti çıxışı gecikdirməkdir,
    /// xəbərdarlığa çevrilsəydi tamamilə mənasız olardı.
    /// </para>
    /// <para>
    /// Qalan dəqiqə <see cref="LeaveOpenResult.CooldownRemainingMinutes"/>-dədir ki,
    /// ekran «bir az sonra cəhd et» deyil, KONKRET rəqəm göstərə bilsin.
    /// </para>
    /// </summary>
    CooldownActive = 10,
}

/// <summary>STEP 1-in nəticəsi.</summary>
/// <param name="Warning">
/// Kvota XƏBƏRDARLIĞI — icazə AÇILIB, lakin hədd aşılıb. Bloklayıcı hal deyil
/// (<see cref="LeaveVerificationOutcome.Ok"/> qaytarılır); ekran bunu işçiyə göstərir,
/// HR_Admin isə audit sətrindən (<c>leave.step1.*_exceeded</c>) görür.
/// </param>
/// <param name="CooldownRemainingMinutes">
/// <see cref="LeaveVerificationOutcome.CooldownActive"/> halında soyumadan qalan dəqiqə
/// (yuxarı yuvarlaqlaşdırılmış). Digər hallarda 0.
/// </param>
/// <param name="CooldownRule">
/// Bloklayan soyuma qaydası: <c>Lunch</c>/<c>Tea</c> — həmin növün öz həddi;
/// <c>None</c> — ümumi hədd (bütün icazələr). Ekran mesajı bunu adlandırır ki, işçi
/// «niyə naharı gözləyirəm, axı çaydan qayıtmışam?» sualı ilə qalmasın.
/// </param>
public sealed record LeaveOpenResult(
    LeaveVerificationOutcome Outcome,
    KompasOS.Core.Domain.Leaves.LeaveRequest? Request,
    LeaveQuotaWarning Warning = LeaveQuotaWarning.None,
    int CooldownRemainingMinutes = 0,
    KompasOS.Core.Domain.Leaves.BreakKind CooldownRule = KompasOS.Core.Domain.Leaves.BreakKind.None);

/// <summary>
/// Kvota xəbərdarlığı — SPEC-in «aşılma BLOKLAMIR, xəbərdarlıq edir» qaydasının kod
/// qarşılığı.
///
/// <para>
/// <b>Niyə ayrı tipdir:</b> <see cref="LeaveVerificationOutcome"/> «əməliyyat baş tutdumu»
/// sualına cavab verir, bu isə «baş tutdu, AMMA diqqət» deməkdir. İkisi bir enum-da
/// olanda məhz köhnə səhv yaranmışdı: xəbərdarlıq nəticə kimi oxunub axını bloklayırdı.
/// </para>
/// </summary>
public enum LeaveQuotaWarning
{
    None = 0,

    /// <summary>Gündəlik fasilə sayı (<c>LUNCH_BREAK_DAILY_COUNT</c> / <c>TEA_BREAK_DAILY_COUNT</c>) aşılıb.</summary>
    BreakLimitExceeded = 1,

    /// <summary>Aylıq icazə dəqiqələri həddi (<c>MONTHLY_LEAVE_MINUTES_LIMIT</c>) aşılıb.</summary>
    MonthlyLimitExceeded = 2,
}

/// <param name="Fine">STEP 3-də yaradılmış AUTO_DELAY cəriməsi. <c>null</c> iki HALDA olur və
/// ikisi də normaldır: (a) gecikmə yoxdur, (b) Root gecikmə dərəcəsini təyin etməyib
/// (BR-002, <see cref="LatenessFinePolicy"/>). Cərimə YARADILA BİLMƏDİYİ hal isə burada deyil,
/// atılan istisnada görünür.</param>
public sealed record LeaveVerifyResult(
    LeaveVerificationOutcome Outcome,
    LeavePenalty? Penalty,
    Fine? Fine = null);
