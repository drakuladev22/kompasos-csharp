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
    /// </summary>
    public async Task<CheckInResult> StartAsync(Guid employeeId, string pin, CancellationToken ct = default)
    {
        // STEP A: server vaxtı — lokal saata etibar etmirik
        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("checkin.step_a.untrusted_clock", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.UntrustedClock, null);
        }

        // STEP B (birinci hissə): PIN
        var creds = await _creds.GetAsync(employeeId, ct).ConfigureAwait(false);
        if (creds is null || creds.IsDeactivated || string.IsNullOrEmpty(creds.PinHash) || !_hasher.Verify(pin, creds.PinHash))
        {
            await _audit.WriteAsync("checkin.step_b.invalid_pin", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.InvalidPin, null);
        }

        // STEP B (ikinci hissə): Face Control
        var face = await _face.VerifyAsync(employeeId, FaceGatePoint.StepA, ct).ConfigureAwait(false);
        if (face.Outcome == FaceGateOutcome.Locked || face.Outcome == FaceGateOutcome.Blocked)
        {
            await _audit.WriteAsync("checkin.step_b.face_blocked", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.FaceRejected, null);
        }

        // Attendance yaradılır — status PENDING_VERIFICATION; STEP C operator təsdiqindən sonra VERIFIED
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
