using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 STEP C — kamera operatoru attendance-ı təsdiq/rədd edir.
/// Rədd üçün səbəb ≥10 simvol olmalıdır (SPEC tələbi).
/// <para>
/// <b>K-20 düzəlişi — RUNTIME icazə yoxlaması.</b> Bu sinif əvvəl heç bir icazə yoxlamırdı;
/// sənədi «<c>can_verify_returns</c> əvvəl <see cref="PermissionGuard"/>-da yoxlanılıb»
/// deyirdi, halbuki <see cref="PermissionGuard.CanGrant"/> flag-in KİMƏ VERİLƏ biləcəyini
/// həll edir — aktorun onu HAZIRDA DAŞIYIB-daşımadığını yox. Yəni çağıran kim olursa olsun
/// davamiyyəti təsdiqləyə bilirdi, üstəlik bu yol <b>pul cəriməsi yazır</b>.
/// Yoxlama indi hər iki giriş nöqtəsində, hər hansı yazıdan ƏVVƏL aparılır.
/// </para>
/// <para>
/// <b>İŞƏ GECİKMƏ CƏRİMƏSİ:</b> təsdiq uğurlu olub davamiyyət sətri gecikmə göstərirsə
/// (<c>is_late</c>), <see cref="LatenessFinePolicy"/> ilə hesablanmış
/// <see cref="FineSource.AutoLateArrival"/> cəriməsi yazılır. Bu, çox-aqreqatlı
/// əməliyyatdır — Saga qaydası <see cref="ApproveAsync"/> sənədində.
/// </para>
/// <para>
/// <b>Batch D — Wave 8 pattern nümunəsi:</b> UI-dan gələn <see cref="StoreScope"/> və
/// <c>recordStoreId</c> yoxlanılır ki, Store Manager başqa mağazanın attendance-ini təsdiq
/// edə bilməsin. Kamera operatoru rolu STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/>
/// daşıyır — kioskun bağlı olduğu tək mağazadan kənar record-a onsuz da toxuna bilməz.
/// HR_Admin isə <see cref="StoreScope.AllStores"/> ilə həmişə keçir. Bu UC 21 UC-nin PATTERN
/// nümunəsidir; digərləri Batch D mini-wave-lərində sıralanacaq.
/// </para>
/// <para>
/// <b>Niyə <c>recordStoreId</c> method parametri (constructor-injected accessor deyil):</b>
/// bu UC-ni çağıran ViewModel <c>attendance_records</c> siyahısını gördüyünə görə hər sətrin
/// <c>store_id</c>-sini onsuz da əlində saxlayır (repository sxema-adaptive query-si
/// gətirir). Method arg defense-in-depth qatıdır — HƏTTA UI səhvən yanlış storeId ötürsə,
/// Batch D mini-wave-də adapter səviyyəli <c>WHERE store_id IN (@scope)</c> filter-i eyni
/// sətri onsuz da qaytarmayacaq. İki qat lazımdır: UC assertion audit yazır, repo filter
/// heç bir sətir qaytarmır (fail-closed).
/// </para>
/// </summary>
public sealed class AttendanceApprovalUseCase
{
    private const int MinRejectReasonLength = 10;

    private readonly IAttendanceStore _attendance;
    private readonly IAuditLog _audit;
    private readonly IDomainEventDispatcher? _events;
    private readonly IServerClock? _clock;
    private readonly FineIssuanceUseCase _fines;
    private readonly ISystemLimits _limits;
    private readonly IPermissionService _permissions;

    private static readonly string VerifyReturnsKey =
        PermissionCatalog.DbKey(Permission.CanVerifyReturns);

    /// <param name="fines">İŞƏ GECİKMƏ cəriməsi addımı. <b>Məcburi asılılıqdır</b> (opsional
    /// <c>null</c> DEYİL) — <c>LeaveVerificationUseCase</c> ilə eyni mülahizə: söndürülə bilən
    /// asılılıq «cərimə niyə yaranmadı?» sualını DI səhvi ilə iş qaydası arasında ayırd edilməz
    /// edərdi. Pul cəriməsinin söndürülməsi Root parametridir
    /// (<see cref="SystemLimitKey.LateArrivalFineRatePerMinute"/> = 0), DI qurğusu deyil.</param>
    /// <param name="limits">Gecikmə dərəcəsi/tavanı (BR-002) və etiraz pəncərəsi Root parametrləri.</param>
    /// <param name="permissions">K-20: <c>can_verify_returns</c> runtime yoxlaması.
    /// <b>Məcburi asılılıqdır</b> — opsional olsaydı, DI-da unudulan gün qapı sükutla
    /// açılardı və bunu heç nə göstərməzdi.</param>
    /// <param name="events">Opsional — rədd bildirişi (<c>MorningCheckInRejectedEvent</c>).
    /// Bildiriş ƏLAVƏDİR: dispatcher yoxdursa rədd yenə yazılır, sadəcə işçiyə zəng getmir.</param>
    /// <param name="clock">Hadisənin vaxtı (TIME-1). Yoxdursa hadisə yayılmır.</param>
    public AttendanceApprovalUseCase(
        IAttendanceStore attendance,
        IAuditLog audit,
        FineIssuanceUseCase fines,
        ISystemLimits limits,
        IPermissionService permissions,
        IDomainEventDispatcher? events = null,
        IServerClock? clock = null)
    {
        _events = events;
        _clock = clock;
        _attendance = attendance;
        _audit = audit;
        _fines = fines ?? throw new ArgumentNullException(nameof(fines));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>
    /// Aktorun <c>can_verify_returns</c> flag-ini HAZIRDA daşıdığını yoxlayır.
    /// <para>
    /// Rədd edilən cəhd auditə yazılır: icazəsiz təsdiq cəhdi təhlükəsizlik hadisəsidir,
    /// sükutla yox olmamalıdır.
    /// </para>
    /// </summary>
    private async Task RequireVerifyPermissionAsync(
        StoreScope actorStoreScope, Guid operatorId, string operation, CancellationToken ct)
    {
        var allowed = await _permissions
            .HasPermissionAsync(actorStoreScope.Tenant, operatorId, VerifyReturnsKey, ct)
            .ConfigureAwait(false);
        if (allowed) return;

        await _audit.WriteAsync($"{operation}.denied", operatorId, actorStoreScope.Tenant, ct)
            .ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            "Davamiyyəti təsdiqləmək üçün «can_verify_returns» səlahiyyəti tələb olunur.");
    }

    /// <summary>
    /// STEP C təsdiqi + İŞƏ GECİKMƏ cəriməsi.
    /// <para>
    /// <b>SAGA (naxış <c>LeaveVerificationUseCase.VerifyReturnInternalAsync</c>-dən):</b>
    /// addım 1 davamiyyət sətrini VERIFIED edir, addım 2 gecikmə varsa cərimə yazır.
    /// Addım 2 uğursuz olarsa addım 1 <see cref="IAttendanceStore.RevertVerificationAsync"/>
    /// ilə KOMPENSASİYA olunur və <c>checkin.step_c.fine_failed</c> auditə düşür;
    /// kompensasiyanın özü də uğursuz olarsa sətir <c>checkin.step_c.pending_reconciliation</c>
    /// kimi işarələnir. <b>İstisna heç bir halda UDULMUR</b> — çağıran qat «təsdiqləndi»
    /// cavabı almamalıdır, çünki cərimə yazılmayıb və qeyd yarımçıq haldadır.
    /// </para>
    /// <para>
    /// <b>BR-002:</b> Root <c>LATE_ARRIVAL_FINE_RATE_PER_MINUTE</c> dərəcəsini təyin
    /// etməyibsə (defolt <c>0.00</c>) cərimə YARANMIR — təsdiq normal başa çatır. Bu, səssiz
    /// nasazlıq deyil, Root qərarıdır (bax <see cref="LatenessFinePolicy"/>).
    /// </para>
    /// </summary>
    public async Task<bool> ApproveAsync(
        StoreScope actorStoreScope,
        Guid recordStoreId,
        Guid attendanceId,
        Guid operatorId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null)
            throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D scope check — StoreScopeViolationException fail-closed atır; audit
        // pipeline `IsSecurityCritical=true` görüb ayrıca alarm channel-ə yönləndirir.
        actorStoreScope.Assert(recordStoreId, "attendance.approve");

        // K-20: səlahiyyət yoxlaması HƏR yazıdan ƏVVƏL — bu yol pul cəriməsi yaradır.
        await RequireVerifyPermissionAsync(actorStoreScope, operatorId, "checkin.step_c.approve", ct)
            .ConfigureAwait(false);

        // ───────────────── SAGA addım 1: davamiyyət təsdiqi ───────────────── //
        var result = await _attendance.VerifyAsync(attendanceId, operatorId, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            await _audit.WriteAsync("checkin.step_c.approve_failed", operatorId, actorStoreScope.Tenant, ct)
                .ConfigureAwait(false);
            return false;
        }

        // ───────────────── SAGA addım 2: işə gecikmə cəriməsi ───────────────── //
        try
        {
            await IssueLateArrivalFineAsync(actorStoreScope, attendanceId, result, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            var compensated = await TryCompensateVerificationAsync(attendanceId, operatorId, ct).ConfigureAwait(false);
            await _audit.WriteAsync(
                compensated ? "checkin.step_c.fine_failed" : "checkin.step_c.pending_reconciliation",
                operatorId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
            // İstisna UDULMUR (CLAUDE.md §5).
            throw;
        }

        await _audit.WriteAsync("checkin.step_c.approved", operatorId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// SAGA addım 2 — <see cref="LatenessFinePolicy"/> ilə hesablanmış işə gecikmə cəriməsi.
    /// <para>
    /// <b>Cərimənin bazası klik anı DEYİL:</b> <paramref name="verified"/>-dəki
    /// <c>LateMinutes</c> DB-nin təsdiq anında gördüyü dəyərdir (<c>UPDATE … RETURNING</c>),
    /// yəni operator sətri nə vaxt açdığından asılı deyil — CLAUDE.md §5 «VERIFIED time».
    /// </para>
    /// <para>Gecikmə yoxdursa və ya dərəcə 0-dırsa <c>null</c> qaytarır (cərimə yaranmır).</para>
    /// </summary>
    private async Task<Fine?> IssueLateArrivalFineAsync(
        StoreScope actorStoreScope, Guid attendanceId, AttendanceVerifyResult verified, CancellationToken ct)
    {
        if (!verified.IsLate || verified.LateMinutes <= 0) return null;

        // Gecikmə var, amma sətrin kimliyi natamamdır — bu, adapter müqaviləsinin
        // POZULMASIDIR (uydurma Guid.Empty ilə cərimə yazmaq YANLIŞ işçinin cibindən
        // pul kəsmək deməkdir). Fail-loud: Saga kompensasiyaya düşür.
        if (verified.TenantId is not Guid tenantId ||
            verified.EmployeeId is not Guid employeeId ||
            verified.StoreId is not Guid storeId)
        {
            throw new InvalidOperationException(
                $"Davamiyyət sətri {attendanceId} gecikmə göstərir, lakin tenant/işçi/mağaza " +
                "identifikatorları natamamdır — cərimə yazıla bilmədi.");
        }

        var scope = TenantScope.Create(tenantId);

        // Defense-in-depth: yuxarıdakı assertion UI-dan gələn `recordStoreId` üzərində idi,
        // bu isə DB-nin qaytardığı FAKTİKİ mağaza/tenant. İkisi fərqlənə bilər (UI səhv sətir
        // ötürsə) və cərimə məhz DB dəyərinə yazılacaq.
        actorStoreScope.Tenant.Assert(tenantId, "attendance.approve.late_fine");
        actorStoreScope.Assert(storeId, "attendance.approve.late_fine");

        var rate = await _limits.GetDecimalAsync(
            scope, LatenessFinePolicy.RateKeyFor(LatenessKind.WorkArrival), ct).ConfigureAwait(false);
        var max = await _limits.GetDecimalAsync(
            scope, LatenessFinePolicy.MaxKeyFor(LatenessKind.WorkArrival), ct).ConfigureAwait(false);

        var amount = LatenessFinePolicy.From(LatenessKind.WorkArrival, rate, max)
            .AmountFor(verified.LateMinutes);
        if (amount.IsZero) return null;   // BR-002 — Root dərəcəni təyin etməyib.

        // Etiraz pəncərəsi tenant parametridir; qüsurlu (≤0) dəyər 72 saatlıq SPEC defoltuna
        // düşür — sıfır pəncərə işçinin etiraz hüququnu tamamilə silərdi.
        var appealWindowHours = await _limits
            .GetIntAsync(scope, SystemLimitKey.FineAppealWindowHours, ct).ConfigureAwait(false);
        if (appealWindowHours <= 0) appealWindowHours = Fine.DefaultAppealWindowHours;

        return await _fines.IssueLateArrivalAsync(
            actorStoreScope,
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            attendanceRecordId: attendanceId,
            amount: amount,
            // Determinist açar: təkrar təsdiq / ikiqat klik İKİNCİ cərimə yaratmır
            // (DB-də `uq_fines_one_live_auto_late_arrival_per_attendance` ikinci qatdır).
            idempotencyKey: FineIssuanceUseCase.LateArrivalIdempotencyKey(tenantId, attendanceId),
            appealWindowHours: appealWindowHours,
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Kompensasiya cəhdi — sətir yenidən <c>PENDING_VERIFICATION</c> olur və operator
    /// təkrar cəhd edə bilir.
    /// <para>
    /// Kompensasiyanın ÖZ istisnası udulur və <c>false</c> qaytarılır: bu nöqtədə ORİJİNAL
    /// səbəb (cərimə nasazlığı) daha vacibdir və o, çağıran tərəfə ötürülür. Uğursuz
    /// kompensasiya sükutla itmir — <c>checkin.step_c.pending_reconciliation</c> auditə düşür.
    /// </para>
    /// </summary>
    private async Task<bool> TryCompensateVerificationAsync(Guid attendanceId, Guid operatorId, CancellationToken ct)
    {
        try
        {
            return await _attendance.RevertVerificationAsync(attendanceId, operatorId, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <param name="employeeId">
    /// Gəlişi rədd edilən işçi — «Səhər girişiniz rədd edildi» bildirişinin alıcısı.
    /// <b>Niyə parametr (canlı QA, 2026-09-27):</b> rədd aqreqatdan deyil, birbaşa port
    /// yazısından keçir, yəni <c>AttendanceRecord.Reject</c>-in hadisəsi HEÇ VAXT yaranmırdı və
    /// işçi rəddin səbəbini heç yerdən öyrənmirdi. Növbə ekranının sətrində işçi onsuz da var.
    /// </param>
    public async Task<ApproveResult> RejectAsync(
        StoreScope actorStoreScope,
        Guid recordStoreId,
        Guid attendanceId,
        Guid operatorId,
        string reason,
        Guid? employeeId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null)
            throw new ArgumentNullException(nameof(actorStoreScope));

        actorStoreScope.Assert(recordStoreId, "attendance.reject");

        // K-20: rədd də davamiyyət sətrini dəyişir — eyni qapıdan keçir.
        await RequireVerifyPermissionAsync(actorStoreScope, operatorId, "checkin.step_c.reject", ct)
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < MinRejectReasonLength)
            return ApproveResult.Rejected("Səbəb ən azı 10 simvol olmalıdır.");
        var ok = await _attendance.RejectAsync(attendanceId, operatorId, reason.Trim(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "checkin.step_c.rejected" : "checkin.step_c.reject_failed", operatorId, actorStoreScope.Tenant, ct).ConfigureAwait(false);

        // Hadisə YAZIDAN və AUDİTDƏN SONRA — geri qaytarılmış rədd haqqında bildiriş getməsin.
        if (ok && employeeId is Guid employee && _events is not null && _clock is not null)
        {
            var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(
                new[]
                {
                    new Domain.Attendance.MorningCheckInRejectedEvent(
                        attendanceId, actorStoreScope.Tenant.TenantId, employee, recordStoreId,
                        operatorId, reason.Trim(), now),
                },
                ct).ConfigureAwait(false);
        }

        return ok ? ApproveResult.Ok : ApproveResult.Rejected("Baza əməliyyatı uğursuz oldu.");
    }
}

public sealed record ApproveResult(bool IsOk, string? ErrorMessage)
{
    public static readonly ApproveResult Ok = new(true, null);
    public static ApproveResult Rejected(string msg) => new(false, msg);
}
