using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Morning Check-in STEP A/B/C axını.
/// <list type="bullet">
/// <item><b>STEP A:</b> Server vaxtı yoxlaması (lokal saata ETİBAR EDILMIR)</item>
/// <item><b>STEP B:</b> PIN + Face Control (18 anti-fraud bənd)</item>
/// <item><b>STEP C:</b> Kamera Operatoru təsdiqi (dual-control)</item>
/// </list>
/// Hər addım <see cref="IAuditLog"/>-a yazılır. Faktiki attendance_records INSERT-i
/// <see cref="IAttendanceStore"/>-un öz üzərinədir (server-side trigger vaxtı zəmanətli edir).
/// <para>
/// <b>Batch D — Wave 10 D3 StoreScope integration:</b> <see cref="StartAsync"/>
/// <see cref="StoreScope"/> və işçinin bağlı olduğu <c>employeeStoreId</c> qəbul edir.
/// <b>Camera Operator STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/> daşıyır</b> —
/// başqa mağazanın işçisinin check-in-inə əl atsa fail-closed
/// (<see cref="StoreScopeViolationException"/>) atılır. HR_Admin
/// (<see cref="StoreScope.AllStores"/>) hər hansı mağazanın işçisini keçirə bilər;
/// Store Manager isə öz mağaza siyahısındakı işçilər üçün keçir.
/// <b>Niyə method parametri</b> (constructor accessor deyil): UI kiosk cari mağazanı
/// login zamanı bilir və işçini seçəndə <c>employees.store_id</c>-ni onsuz da əlində
/// saxlayır (kiosk enrollment). Method arg defense-in-depth qatıdır — repo query onsuz
/// da scope-filtered olacaq, UC assertion isə audit-critical alarm channel-ə yazır.
/// </para>
/// </summary>
public sealed class MorningCheckInUseCase
{
    private readonly IServerClock _clock;
    private readonly IPinHasher _hasher;
    private readonly IEmployeeCredentialsStore _creds;
    private readonly IFaceControlService _face;
    private readonly IAttendanceStore _attendance;
    private readonly IAuditLog _audit;

    public MorningCheckInUseCase(
        IServerClock clock,
        IPinHasher hasher,
        IEmployeeCredentialsStore creds,
        IFaceControlService face,
        IAttendanceStore attendance,
        IAuditLog audit)
    {
        _clock = clock;
        _hasher = hasher;
        _creds = creds;
        _face = face;
        _attendance = attendance;
        _audit = audit;
    }

    /// <summary>
    /// STEP A → STEP B keçidi (STEP C dual-control — operator ekranından).
    /// Uğurlu halda <see cref="WorkerState.CheckingIn"/> vəziyyəti yaradır; STEP C təsdiqi
    /// ayrı use-case-də (<see cref="AttendanceApprovalUseCase"/>) həyata keçirilir.
    /// <para>
    /// Wave 10 D3: <paramref name="actorStoreScope"/> Camera Operator kioskun bağlı olduğu
    /// tək mağazanı əhatə edir (<see cref="StoreScope.SingleStore"/>);
    /// <paramref name="employeeStoreId"/> isə yoxlanılan işçinin bağlı olduğu mağazadır.
    /// Uyğunsuzluqda <see cref="StoreScopeViolationException"/> fail-closed atılır — sonrakı
    /// PIN/Face yoxlamaları çağırılmır (istisna adit alarm-a düşür).
    /// </para>
    /// </summary>
    public async Task<CheckInResult> StartAsync(
        StoreScope actorStoreScope,
        Guid employeeId,
        Guid employeeStoreId,
        string pin,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 10 D3 scope check — STEP A-dan ƏVVƏL. Motivasiya: STEP A kifayət qədər
        // ucuz olsa da (server vaxtı), assertion sıralaması "authorization first" qaydasına
        // uyğun olmalıdır — səlahiyyəti/scope-u olmayan aktor üçün heç bir sonrakı iş yolu
        // (audit-də belə "attempted_checkin" göstərilmir; StoreScopeViolationException özü
        // security-critical audit yoluna qoşulur).
        actorStoreScope.Assert(employeeStoreId, "checkin.step_a");

        return await StartInternalAsync(actorStoreScope.Tenant, employeeId, pin, ct).ConfigureAwait(false);
    }

    // ─── Wave 10 D3 backwards-compat: köhnə imza test/legacy kod üçün AllStores(Root) ilə
    // keçir və Guid.Empty employeeStoreId assertion-a düşməsin deyə birbaşa daxili yola
    // gedir. Yeni çağırılar StoreScope overload-una köçürülməlidir.
    [Obsolete("Wave 10 D3: StoreScope overload istifadə et — kiosk mağaza sərhədi assertion tələb olunur.")]
    public Task<CheckInResult> StartAsync(Guid employeeId, string pin, CancellationToken ct = default)
    {
        // Legacy yol: employeeStoreId məlum deyil — assertion-ı atlamaq üçün StartInternal-i
        // birbaşa çağırırıq (audit trail "legacy_no_store_scope" ilə fərqləndirilə bilər;
        // hazırda ayrıca audit key yazılmır çünki köhnə davranışı hərfən qorumaq lazımdır).
        return StartInternalAsync(TenantScope.Root, employeeId, pin, ct);
    }

    private async Task<CheckInResult> StartInternalAsync(TenantScope scope, Guid employeeId, string pin, CancellationToken ct)
    {
        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("checkin.step_a.untrusted_clock", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.UntrustedClock, null);
        }
        var creds = await _creds.GetAsync(scope, employeeId, ct).ConfigureAwait(false);
        if (creds is null || creds.IsDeactivated || string.IsNullOrEmpty(creds.PinHash) || !_hasher.Verify(pin, creds.PinHash))
        {
            await _audit.WriteAsync("checkin.step_b.invalid_pin", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.InvalidPin, null);
        }
        var face = await _face.VerifyAsync(employeeId, FaceGatePoint.StepA, ct).ConfigureAwait(false);
        if (face.Outcome == FaceGateOutcome.Locked || face.Outcome == FaceGateOutcome.Blocked)
        {
            await _audit.WriteAsync("checkin.step_b.face_blocked", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.FaceRejected, null);
        }
        var attendanceId = await _attendance.CreatePendingAsync(employeeId, serverTime, ct).ConfigureAwait(false);
        await _audit.WriteAsync("checkin.step_b.pending", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new CheckInResult(CheckInOutcome.PendingOperatorApproval, attendanceId);
    }
}

public enum CheckInOutcome
{
    UntrustedClock = 0,
    InvalidPin = 1,
    FaceRejected = 2,
    PendingOperatorApproval = 3,
    Verified = 4
}

public sealed record CheckInResult(CheckInOutcome Outcome, Guid? AttendanceId);

public interface IServerClock
{
    /// <summary>SPEC — server vaxtı (NTP-yə qarşı yoxlanmış). Lokal DateTime.Now istifadə OLUNMUR.</summary>
    Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default);
}

public interface IAttendanceStore
{
    Task<Guid> CreatePendingAsync(Guid employeeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default);
    Task<bool> VerifyAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default);
    Task<bool> RejectAsync(Guid attendanceId, Guid rejectedByOperatorId, string reason, CancellationToken cancellationToken = default);
}
