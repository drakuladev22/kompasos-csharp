using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — STEP1 (icazə sorğusu). STEP2 = <see cref="PermissionApprovalUseCase"/>,
/// STEP3 = <see cref="ReturnConfirmationUseCase"/>.
/// STEP1 yalnız 🟢 Mağazada (OnDuty) statusundan aktivdir.
/// </summary>
public sealed class PermissionRequestUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public PermissionRequestUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<Guid> RequestAsync(Guid employeeId, LeaveReason reason, DateTimeOffset? plannedReturn, string? note, CancellationToken ct = default)
    {
        var id = await _store.CreateAsync(new LeaveRequest(Guid.NewGuid(), employeeId, reason, plannedReturn, note, LeaveStatus.PendingApproval), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step1.requested", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return id;
    }
}

/// <summary>SPEC Faza 3 — STEP2. Kamera Operatoru VƏ YA HR_Admin unified queue-dan təsdiq/rədd.</summary>
public sealed class PermissionApprovalUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public PermissionApprovalUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<bool> ApproveAsync(Guid requestId, Guid approverId, CancellationToken ct = default)
    {
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Approved, approverId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step2.approved" : "leave.step2.approve_failed", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> RejectAsync(Guid requestId, Guid approverId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10) return false;
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Rejected, approverId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step2.rejected" : "leave.step2.reject_failed", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

/// <summary>SPEC Faza 3 — STEP3. İşçi qayıdışını təsdiq edir; operator/manager finalize.</summary>
public sealed class ReturnConfirmationUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public ReturnConfirmationUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<bool> ConfirmAsync(Guid requestId, Guid confirmerId, CancellationToken ct = default)
    {
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Returned, confirmerId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step3.returned" : "leave.step3.confirm_failed", confirmerId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public enum LeaveReason { Vacation, Sick, Late, EarlyLeave, Personal, Other }

public enum LeaveStatus { PendingApproval, Approved, Rejected, Returned, Expired }

public sealed record LeaveRequest(
    Guid Id,
    Guid EmployeeId,
    LeaveReason Reason,
    DateTimeOffset? PlannedReturn,
    string? Note,
    LeaveStatus Status);

public interface IPermissionFlowStore
{
    Task<Guid> CreateAsync(LeaveRequest request, CancellationToken cancellationToken = default);
    Task<bool> SetStatusAsync(Guid requestId, LeaveStatus status, Guid actorId, CancellationToken cancellationToken = default);
}
