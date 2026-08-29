using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.OpenShifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.OpenShifts;

/// <summary>
/// SPEC Faza 6 — Açıq növbə bazarı (Python <c>open_shift_market.py</c> kompakt köçürməsi).
/// <para>
/// <b>«İlk basan qazanır» yarışı repo qatındadır:</b> <see cref="IOpenShiftRepository.TryClaimAsync"/>
/// şərti UPDATE + rowcount ilə həll edir. UseCase yalnız artıq qazanılmış nəticəni obyektə yazır.
/// Aqreqat qatı (<see cref="OpenShiftPosting.Claim"/>) yerli yoxlamadan keçir — DEFENSE-IN-DEPTH.
/// </para>
/// </summary>
public sealed class OpenShiftMarketUseCase
{
    private readonly IOpenShiftRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public OpenShiftMarketUseCase(
        IOpenShiftRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    // ─────────────────────────── POST ─────────────────────────── //

    /// <summary>Admin yeni açıq növbə elanı yaradır. Eyni slot üçün ikinci açıq elan bloklanır.</summary>
    public async Task<OpenShiftResult> PostAsync(
        Guid tenantId, OpenShiftSlot slot, Guid postedBy, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        // uq_open_shift_one_open_per_slot güzgüsü.
        var duplicate = await _repo.FindOpenBySlotAsync(tenantId, slot, ct).ConfigureAwait(false);
        if (duplicate is not null)
        {
            await _audit.WriteAsync("openshift.post.duplicate_slot", postedBy, TenantScope.Root, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.DuplicateSlot, duplicate);
        }

        var posting = new OpenShiftPosting(
            postingId: Guid.NewGuid(), tenantId: tenantId, slot: slot,
            postedBy: postedBy, createdAt: now);

        await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(posting.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.post.created", postedBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── CLAIM (İLK BASAN QAZANIR) ─────────────────────────── //

    public async Task<OpenShiftResult> ClaimAsync(
        Guid tenantId, Guid postingId, Guid employeeId, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        // Şərti UPDATE — yarışın həqiqi qapağı.
        var won = await _repo.TryClaimAsync(tenantId, postingId, employeeId, now, ct).ConfigureAwait(false);
        if (!won)
        {
            await _audit.WriteAsync("openshift.claim.race_lost", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            var latest = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.RaceLost, latest);
        }

        // Yarışı qazandıqdan sonra oxuyub aqreqat üzərində defense-in-depth check.
        var posting = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (posting is null)
            return new OpenShiftResult(OpenShiftOutcome.NotFound, null);
        await _audit.WriteAsync("openshift.claim.won", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── RELEASE (OP-4) ─────────────────────────── //

    /// <summary>Tutulmuş növbəni bazara qaytarır. Səbəb məcburidir.</summary>
    public async Task<OpenShiftResult> ReleaseAsync(
        Guid tenantId, Guid postingId, Guid releasedBy, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        var posting = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (posting is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);

        try { posting.Release(releasedBy, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("openshift.release.invalid_state", releasedBy, TenantScope.Root, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.InvalidState, posting);
        }

        await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(posting.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.release.done", releasedBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── CANCEL (ADMIN) ─────────────────────────── //

    public async Task<OpenShiftResult> CancelAsync(
        Guid tenantId, Guid postingId, Guid cancelledBy, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        var posting = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (posting is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);

        try { posting.Cancel(cancelledBy, now, reason); }
        catch (InvalidOperationException)
        {
            return new OpenShiftResult(OpenShiftOutcome.InvalidState, posting);
        }

        await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.cancel.done", cancelledBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── EXPIRE CYCLE (planlaşdırılmış) ─────────────────────────── //

    public async Task<int> RunExpiryCycleAsync(Guid tenantId, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted) return 0;

        var expired = await _repo.ListExpiredOpenAsync(tenantId, now, ct).ConfigureAwait(false);
        var count = 0;
        foreach (var posting in expired)
        {
            if (!posting.Expire(now)) continue;
            await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
            count++;
        }
        return count;
    }
}

public enum OpenShiftOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    DuplicateSlot = 3,
    RaceLost = 4,
    InvalidState = 5,
}

public sealed record OpenShiftResult(OpenShiftOutcome Outcome, OpenShiftPosting? Posting);
