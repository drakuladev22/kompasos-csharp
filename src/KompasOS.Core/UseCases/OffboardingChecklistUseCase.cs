using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Offboarding;

/// <summary>
/// SPEC v2 Faza 3.4 — Offboarding checklist axını (Python <c>offboarding_checklist.py</c> köçürməsi).
/// <para>
/// <b>Deaktivasiyanı BLOKLAMIR</b> — «işdən çıxarma hüquqi faktdır». Deaktivasiya uğurla bitdikdən
/// SONRA yaradılır. <see cref="EmployeeOffboardingChecklist.Complete"/> is_blocking bəndlər həll
/// olunmadıqda rədd edir.
/// </para>
/// </summary>
public sealed class OffboardingChecklistUseCase
{
    private readonly IOffboardingChecklistRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public OffboardingChecklistUseCase(
        IOffboardingChecklistRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>Deaktivasiyadan SONRA — checklist yaradılır (IN_PROGRESS).</summary>
    public async Task<OffboardingResult> CreateAsync(
        Guid tenantId, Guid employeeId, Guid initiatedBy,
        IEnumerable<OffboardingChecklistItem> items,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OffboardingResult(OffboardingOutcome.UntrustedClock, null);

        // İkinci açıq checklist yaradılmasın (idempotency).
        var existing = await _repo.FindOpenForEmployeeAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (existing is not null)
            return new OffboardingResult(OffboardingOutcome.AlreadyOpen, existing);

        var checklist = new EmployeeOffboardingChecklist(
            checklistId: Guid.NewGuid(), tenantId: tenantId,
            employeeId: employeeId, initiatedBy: initiatedBy,
            createdAt: now, updatedAt: now, items: items);

        await _repo.SaveAsync(checklist, ct).ConfigureAwait(false);
        await _audit.WriteAsync("offboarding.created", initiatedBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new OffboardingResult(OffboardingOutcome.Ok, checklist);
    }

    public async Task<OffboardingResult> AnswerItemAsync(
        Guid tenantId, Guid checklistId, Guid itemId, bool passed, string? notes = null,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OffboardingResult(OffboardingOutcome.UntrustedClock, null);

        var checklist = await _repo.GetByIdAsync(tenantId, checklistId, ct).ConfigureAwait(false);
        if (checklist is null) return new OffboardingResult(OffboardingOutcome.NotFound, null);

        try { checklist.AnswerItem(itemId, passed, now, notes); }
        catch (InvalidOperationException)
        {
            return new OffboardingResult(OffboardingOutcome.InvalidState, checklist);
        }

        await _repo.SaveAsync(checklist, ct).ConfigureAwait(false);
        return new OffboardingResult(OffboardingOutcome.Ok, checklist);
    }

    /// <summary>Bütün blok bəndləri həll olunmayana qədər Complete rədd edir.</summary>
    public async Task<OffboardingResult> CompleteAsync(
        Guid tenantId, Guid checklistId, Guid completedBy,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OffboardingResult(OffboardingOutcome.UntrustedClock, null);

        var checklist = await _repo.GetByIdAsync(tenantId, checklistId, ct).ConfigureAwait(false);
        if (checklist is null) return new OffboardingResult(OffboardingOutcome.NotFound, null);

        try { checklist.Complete(completedBy, now); }
        catch (ChecklistNotCompletableException)
        {
            await _audit.WriteAsync("offboarding.complete.blocked", completedBy, TenantScope.Root, ct).ConfigureAwait(false);
            return new OffboardingResult(OffboardingOutcome.BlockingItemsRemain, checklist);
        }
        catch (InvalidOperationException)
        {
            return new OffboardingResult(OffboardingOutcome.InvalidState, checklist);
        }

        await _repo.SaveAsync(checklist, ct).ConfigureAwait(false);
        await _audit.WriteAsync("offboarding.completed", completedBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new OffboardingResult(OffboardingOutcome.Ok, checklist);
    }
}

public enum OffboardingOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidState = 3,
    AlreadyOpen = 4,
    BlockingItemsRemain = 5,
}

public sealed record OffboardingResult(OffboardingOutcome Outcome, EmployeeOffboardingChecklist? Checklist);
