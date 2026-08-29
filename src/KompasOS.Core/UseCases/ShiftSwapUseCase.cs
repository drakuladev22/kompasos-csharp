using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Shifts;

/// <summary>
/// SPEC bölmə 3 — Növbə dəyişmə sorğusu axını (Python <c>shift_swap.py</c> köçürməsi).
/// <para>
/// <b>Struktur qaydalar:</b> (1) sorğu təqvimə TOXUNMUR — təsdiqdən sonra çağıran tərəf Shift Matrix-i
/// yeniləyir; (2) Store Manager TƏSDİQ ETMİR, yalnız <see cref="AttachManagerNoteAsync"/>;
/// (3) işçi öz sorğusuna özü qərar verə bilməz.
/// </para>
/// </summary>
public sealed class ShiftSwapUseCase
{
    private readonly IShiftSwapRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public ShiftSwapUseCase(
        IShiftSwapRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<ShiftSwapResult> SubmitAsync(
        Guid tenantId, Guid employeeId, DateOnly targetDate, string reason,
        Guid? requestedModeId = null, Guid? storeId = null,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        ShiftSwapRequest request;
        try
        {
            request = new ShiftSwapRequest(
                requestId: Guid.NewGuid(), tenantId: tenantId,
                employeeId: employeeId, targetDate: targetDate,
                reason: reason, createdAt: now,
                requestedModeId: requestedModeId, storeId: storeId);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("swap.submit.short_reason", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.submit.pending", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }

    /// <summary>Store Manager tövsiyəsi — STATUSU DƏYİŞMİR (bölmə 3).</summary>
    public async Task<ShiftSwapResult> AttachManagerNoteAsync(
        Guid tenantId, Guid requestId, Guid managerId, string note,
        CancellationToken ct = default)
    {
        var (_, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);

        try { request.AttachManagerNote(managerId, note); }
        catch (InvalidOperationException)
        {
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.manager_note.attached", managerId, TenantScope.Root, ct).ConfigureAwait(false);
        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }

    public async Task<ShiftSwapResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);

        try { request.Approve(approverId, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("swap.approve.self_or_decided", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.approve.granted", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }

    public async Task<ShiftSwapResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftSwapResult(ShiftSwapOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null) return new ShiftSwapResult(ShiftSwapOutcome.NotFound, null);

        try { request.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            return new ShiftSwapResult(ShiftSwapOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("swap.reject.done", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new ShiftSwapResult(ShiftSwapOutcome.Ok, request);
    }
}

public enum ShiftSwapOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
}

public sealed record ShiftSwapResult(ShiftSwapOutcome Outcome, ShiftSwapRequest? Request);
