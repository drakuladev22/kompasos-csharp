using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 STEP C — kamera operatoru attendance-ı təsdiq/rədd edir.
/// `can_verify_returns` və digər kamera-only flag-lər əvvəl <see cref="PermissionGuard"/>-da
/// yoxlanılıb; burada yalnız operatorun uyğun rolu daşıdığı təsdiq edilir.
/// Rədd üçün səbəb ≥10 simvol olmalıdır (SPEC tələbi).
/// </summary>
public sealed class AttendanceApprovalUseCase
{
    private const int MinRejectReasonLength = 10;

    private readonly IAttendanceStore _attendance;
    private readonly IAuditLog _audit;

    public AttendanceApprovalUseCase(IAttendanceStore attendance, IAuditLog audit)
    {
        _attendance = attendance;
        _audit = audit;
    }

    public async Task<bool> ApproveAsync(Guid attendanceId, Guid operatorId, CancellationToken ct = default)
    {
        var ok = await _attendance.VerifyAsync(attendanceId, operatorId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "checkin.step_c.approved" : "checkin.step_c.approve_failed", operatorId, ct).ConfigureAwait(false);
        return ok;
    }

    public async Task<ApproveResult> RejectAsync(Guid attendanceId, Guid operatorId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < MinRejectReasonLength)
            return ApproveResult.Rejected("Səbəb ən azı 10 simvol olmalıdır.");
        var ok = await _attendance.RejectAsync(attendanceId, operatorId, reason.Trim(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "checkin.step_c.rejected" : "checkin.step_c.reject_failed", operatorId, ct).ConfigureAwait(false);
        return ok ? ApproveResult.Ok : ApproveResult.Rejected("Baza əməliyyatı uğursuz oldu.");
    }
}

public sealed record ApproveResult(bool IsOk, string? ErrorMessage)
{
    public static readonly ApproveResult Ok = new(true, null);
    public static ApproveResult Rejected(string msg) => new(false, msg);
}
