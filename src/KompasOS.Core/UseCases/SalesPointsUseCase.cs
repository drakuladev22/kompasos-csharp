using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.SalesPoints;

/// <summary>
/// SPEC bölmə 6 — Satış xalları axını (Python <c>sales_points.py</c> kompakt köçürməsi).
/// <para>
/// <b>Cərimə modeli ilə eynilik:</b> fiziki UPDATE yoxdur — <see cref="Correct"/> orijinal dəyəri saxlayır.
/// M-6: EXPIRED etirazı da qərara bağlana bilər (aqreqat qatında).
/// </para>
/// </summary>
public sealed class SalesPointsUseCase
{
    private readonly IPointsEntryRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public SalesPointsUseCase(
        IPointsEntryRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<PointsResult> AwardAsync(
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        int disputeWindowHours = PointsEntry.DefaultDisputeWindowHours,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        PointsEntry entry;
        try
        {
            entry = new PointsEntry(
                entryId: Guid.NewGuid(), tenantId: tenantId,
                employeeId: employeeId, storeId: storeId,
                points: points, awardedAt: now,
                confidence: confidence, salesTransactionId: salesTransactionId,
                grossAmount: grossAmount, disputeWindowHours: disputeWindowHours);
        }
        catch (InvalidPointsException) { return new PointsResult(PointsOutcome.InvalidPoints, null); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidInput, null); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync("points.award", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    public async Task<PointsResult> OpenDisputeAsync(
        Guid tenantId, Guid entryId, string reason, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.OpenDispute(reason, now); }
        catch (InvalidOperationException)
        {
            return new PointsResult(PointsOutcome.InvalidState, entry);
        }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    public async Task<PointsResult> CorrectAsync(
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.Correct(newPoints, decidedBy, now, reason); }
        catch (InvalidPointsException) { return new PointsResult(PointsOutcome.InvalidPoints, entry); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidState, entry); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    public async Task<PointsResult> ReverseAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.Reverse(decidedBy, now, reason); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidState, entry); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    public async Task<PointsResult> RejectDisputeAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.RejectDispute(decidedBy, now, reason); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidState, entry); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }
}

public enum PointsOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    InvalidPoints = 5,
}

public sealed record PointsResult(PointsOutcome Outcome, PointsEntry? Entry);
