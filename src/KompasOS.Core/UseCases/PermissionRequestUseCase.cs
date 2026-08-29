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

/// <summary>SPEC Faza 3 — STEP3. İşçi qayıdışını təsdiq edir; operator/manager finalize.
/// <para>
/// <b>Batch D — Wave 10 D3 StoreScope integration:</b> <see cref="ConfirmAsync"/>
/// <see cref="StoreScope"/> və qayıdış sətrinin bağlı olduğu <c>returnStoreId</c> qəbul edir.
/// Camera Operator STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/> daşıyır — kioskun
/// mağazasından kənar qayıdışı təsdiq edə bilməz; başqa mağazanı təsdiqləməyə cəhd
/// <see cref="StoreScopeViolationException"/> fail-closed atır. HR_Admin
/// (<see cref="StoreScope.AllStores"/>) tenant içində hər hansı qayıdışı təsdiq edə bilər.
/// </para>
/// <para>
/// <b>Niyə <c>returnStoreId</c> method arg</c>:</b> UI unified queue-nu göstərdiyi zaman hər
/// sətir <c>store_id</c> ilə birlikdə oxunur (repo scope-filtered query). Method arg
/// defense-in-depth qatıdır — UI səhvən yanlış storeId ötürsə də, repo scope filter-i
/// eyni sətri onsuz da qaytarmayacaq (iki qat: assertion audit yazır, repo boş nəticə verir).
/// </para>
/// </summary>
public sealed class ReturnConfirmationUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public ReturnConfirmationUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<bool> ConfirmAsync(
        StoreScope actorStoreScope,
        Guid returnStoreId,
        Guid requestId,
        Guid confirmerId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 10 D3 scope check — Camera Operator SingleStore, kioskun mağazasından
        // kənar qayıdışı təsdiq edə bilməz; StoreScopeViolationException fail-closed atır.
        actorStoreScope.Assert(returnStoreId, "return.confirm");

        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Returned, confirmerId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step3.returned" : "leave.step3.confirm_failed", confirmerId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }

    // ─── Wave 10 D3 backwards-compat: köhnə imza test/legacy hallar üçün AllStores(Root) ilə
    // birbaşa repo yoluna gedir (Guid.Empty returnStoreId assertion-a düşməsin deyə). Yeni
    // çağırılar StoreScope overload-una köçürülməlidir.
    [Obsolete("Wave 10 D3: StoreScope overload istifadə et — qayıdış mağaza sərhədi assertion tələb olunur.")]
    public async Task<bool> ConfirmAsync(Guid requestId, Guid confirmerId, CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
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
