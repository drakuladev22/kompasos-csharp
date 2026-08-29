using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Employees;

/// <summary>
/// SPEC v2 Faza 3.3 — Filiallar-arası daimi köçürmə axını (Python <c>employee_transfer.py</c> köçürməsi).
/// <para>
/// <b>DEADLOCK-CRITICAL:</b> <c>can_approve_transfer_request</c> sonuncu daşıyıcısı itsə də sorğu
/// <see cref="WithdrawAsync"/> ilə bağlana bilməlidir — «kiməsə qərar vermək» deyil, «öz tələbindən əl çəkmək».
/// </para>
/// </summary>
public sealed class EmployeeTransferUseCase
{
    private readonly IEmployeeTransferRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public EmployeeTransferUseCase(
        IEmployeeTransferRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<TransferResult> SubmitAsync(
        Guid tenantId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate = null,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        // Bir işçinin AÇIQ transfer sorğusu varsa ikincisi bloklanır.
        var openRequest = await _repo.FindOpenForEmployeeAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (openRequest is not null)
        {
            await _audit.WriteAsync("transfer.submit.already_open", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.AlreadyOpen, openRequest);
        }

        EmployeeTransferRequest request;
        try
        {
            request = new EmployeeTransferRequest(
                requestId: Guid.NewGuid(), tenantId: tenantId,
                employeeId: employeeId,
                fromStoreId: fromStoreId, toStoreId: toStoreId,
                reason: reason, requestedBy: employeeId, createdAt: now,
                effectiveDate: effectiveDate);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("transfer.submit.invalid", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("transfer.submit.pending", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }

    public async Task<TransferResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new TransferResult(TransferOutcome.NotFound, null);

        try { request.Approve(approverId, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("transfer.approve.invalid_or_self", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TransferResult(TransferOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("transfer.approve.granted", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }

    public async Task<TransferResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new TransferResult(TransferOutcome.NotFound, null);

        try { request.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            return new TransferResult(TransferOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("transfer.reject.done", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }

    /// <summary>İşçi öz sorğusunu geri çəkir — DEADLOCK həlli.</summary>
    public async Task<TransferResult> WithdrawAsync(
        Guid tenantId, Guid requestId, Guid employeeId, string? reason = null,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TransferResult(TransferOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new TransferResult(TransferOutcome.NotFound, null);
        // Yalnız sorğu sahibi geri çəkə bilər — auditə düşən şəxs sorğuçu olsun.
        if (request.RequestedBy != employeeId)
            return new TransferResult(TransferOutcome.Unauthorized, request);

        try { request.Withdraw(now, reason); }
        catch (InvalidOperationException)
        {
            return new TransferResult(TransferOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("transfer.withdraw.done", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TransferResult(TransferOutcome.Ok, request);
    }
}

public enum TransferOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    AlreadyOpen = 5,
    Unauthorized = 6,
}

public sealed record TransferResult(TransferOutcome Outcome, EmployeeTransferRequest? Request);
