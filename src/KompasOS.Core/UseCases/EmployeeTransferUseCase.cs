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

    /// <summary>
    /// Köçürmə sorğusu göndərir.
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration:</b> sorğu-verən aktor həm mənbə
    /// (<paramref name="fromStoreId"/>) həm də hədəf (<paramref name="toStoreId"/>) mağazaya çıxışı
    /// olmalıdır. Store Manager öz mağazasından başqa mağazaya işçi köçürməyə cəhd etsə,
    /// hədəf mağaza scope-dan kənar olduğu üçün atılır. HR/CEO/Root <see cref="StoreScopeCategory.AllStores"/>
    /// ilə hər iki tərəfə çıxış tapır.
    /// </para>
    /// </summary>
    public async Task<TransferResult> SubmitAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(fromStoreId, "transfer.submit");
        actorStoreScope.Assert(toStoreId, "transfer.submit");
        return await SubmitInternalAsync(tenantId, employeeId, fromStoreId, toStoreId, reason, effectiveDate, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer from+to scope check tələb edir.")]
    public Task<TransferResult> SubmitAsync(
        Guid tenantId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate = null,
        CancellationToken ct = default) =>
        SubmitInternalAsync(tenantId, employeeId, fromStoreId, toStoreId, reason, effectiveDate, ct);

    private async Task<TransferResult> SubmitInternalAsync(
        Guid tenantId, Guid employeeId, Guid fromStoreId, Guid toStoreId,
        string reason, DateOnly? effectiveDate,
        CancellationToken ct)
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

    /// <summary>Approve — Wave 13 D9: aktor həm mənbə həm hədəf mağazaya çıxışlı olmalıdır.</summary>
    public async Task<TransferResult> ApproveAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new TransferResult(TransferOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.FromStoreId, "transfer.approve");
        actorStoreScope.Assert(loaded.ToStoreId, "transfer.approve");
        return await ApproveInternalAsync(tenantId, requestId, approverId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer scope check tələb edir.")]
    public Task<TransferResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct = default) =>
        ApproveInternalAsync(tenantId, requestId, approverId, ct);

    private async Task<TransferResult> ApproveInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, CancellationToken ct)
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

    /// <summary>Reject — Wave 13 D9: aktor həm mənbə həm hədəf mağazaya çıxışlı olmalıdır.</summary>
    public async Task<TransferResult> RejectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new TransferResult(TransferOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.FromStoreId, "transfer.reject");
        actorStoreScope.Assert(loaded.ToStoreId, "transfer.reject");
        return await RejectInternalAsync(tenantId, requestId, approverId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer scope check tələb edir.")]
    public Task<TransferResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default) =>
        RejectInternalAsync(tenantId, requestId, approverId, reason, ct);

    private async Task<TransferResult> RejectInternalAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct)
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

    /// <summary>İşçi öz sorğusunu geri çəkir — DEADLOCK həlli.
    /// <para>Wave 13 D9: aktorun scope-u sorğunun MƏNBƏ mağazasını əhatə etməlidir (işçi onsuz da
    /// oradan gəlir); HR-in AllStores scope-u da keçir. Bu, deadlock-critical yolun struktur zəmanətini
    /// pozmur — self-withdraw hələ də sanki tələb olunur, sadəcə cross-store spoofing bloklanır.</para>
    /// </summary>
    public async Task<TransferResult> WithdrawAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requestId, Guid employeeId, string? reason = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (loaded is null) return new TransferResult(TransferOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.FromStoreId, "transfer.withdraw");
        return await WithdrawInternalAsync(tenantId, requestId, employeeId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — cross-store transfer scope check tələb edir.")]
    public Task<TransferResult> WithdrawAsync(
        Guid tenantId, Guid requestId, Guid employeeId, string? reason = null,
        CancellationToken ct = default) =>
        WithdrawInternalAsync(tenantId, requestId, employeeId, reason, ct);

    private async Task<TransferResult> WithdrawInternalAsync(
        Guid tenantId, Guid requestId, Guid employeeId, string? reason,
        CancellationToken ct)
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
