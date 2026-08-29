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

    /// <summary>
    /// Satış xalı verir. Wave 13 D9: <paramref name="storeId"/> aktorun scope-unda olmalıdır.
    /// </summary>
    public async Task<PointsResult> AwardAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        int disputeWindowHours = PointsEntry.DefaultDisputeWindowHours,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(storeId, "points.award");
        return await AwardInternalAsync(tenantId, employeeId, storeId, points, confidence, salesTransactionId, grossAmount, disputeWindowHours, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> AwardAsync(
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        int disputeWindowHours = PointsEntry.DefaultDisputeWindowHours,
        CancellationToken ct = default) =>
        AwardInternalAsync(tenantId, employeeId, storeId, points, confidence, salesTransactionId, grossAmount, disputeWindowHours, ct);

    private async Task<PointsResult> AwardInternalAsync(
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence,
        Guid? salesTransactionId, Money? grossAmount,
        int disputeWindowHours,
        CancellationToken ct)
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

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> OpenDisputeAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, string reason, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.open_dispute");
        return await OpenDisputeInternalAsync(tenantId, entryId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> OpenDisputeAsync(
        Guid tenantId, Guid entryId, string reason, CancellationToken ct = default) =>
        OpenDisputeInternalAsync(tenantId, entryId, reason, ct);

    private async Task<PointsResult> OpenDisputeInternalAsync(
        Guid tenantId, Guid entryId, string reason, CancellationToken ct)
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

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> CorrectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.correct");
        return await CorrectInternalAsync(tenantId, entryId, newPoints, decidedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> CorrectAsync(
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct = default) =>
        CorrectInternalAsync(tenantId, entryId, newPoints, decidedBy, reason, ct);

    private async Task<PointsResult> CorrectInternalAsync(
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct)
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

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> ReverseAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.reverse");
        return await ReverseInternalAsync(tenantId, entryId, decidedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> ReverseAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default) =>
        ReverseInternalAsync(tenantId, entryId, decidedBy, reason, ct);

    private async Task<PointsResult> ReverseInternalAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct)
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

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> RejectDisputeAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.reject_dispute");
        return await RejectDisputeInternalAsync(tenantId, entryId, decidedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> RejectDisputeAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default) =>
        RejectDisputeInternalAsync(tenantId, entryId, decidedBy, reason, ct);

    private async Task<PointsResult> RejectDisputeInternalAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct)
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
