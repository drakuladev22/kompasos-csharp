using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Announcements;

/// <summary>
/// SPEC Faza 8 — Elan (broadcast) axını (Python <c>announcements.py</c> kompakt köçürməsi).
/// <para>
/// <b>Bir-tərəfli:</b> reply/thread yoxdur. Fiziki DELETE yoxdur — geri çəkmə soft delete.
/// </para>
/// </summary>
public sealed class AnnouncementUseCase
{
    private readonly IAnnouncementRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public AnnouncementUseCase(
        IAnnouncementRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<AnnouncementResult> BroadcastAsync(
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds = null,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnouncementResult(AnnouncementOutcome.UntrustedClock, null);

        Announcement announcement;
        try
        {
            announcement = new Announcement(
                announcementId: Guid.NewGuid(), tenantId: tenantId,
                createdBy: createdBy,
                titleAz: titleAz, message: message, scope: scope,
                targetStoreIds: targetStoreIds ?? Array.Empty<Guid>(),
                createdAt: now, updatedAt: now);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("announcement.broadcast.invalid", createdBy, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnouncementResult(AnnouncementOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(announcement, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(announcement.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("announcement.broadcast.sent", createdBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnouncementResult(AnnouncementOutcome.Ok, announcement);
    }

    /// <summary>Admin elanı geri çəkir — sətir SİLİNMİR.</summary>
    public async Task<AnnouncementResult> WithdrawAsync(
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnouncementResult(AnnouncementOutcome.UntrustedClock, null);

        var announcement = await _repo.GetByIdAsync(tenantId, announcementId, ct).ConfigureAwait(false);
        if (announcement is null)
            return new AnnouncementResult(AnnouncementOutcome.NotFound, null);

        try { announcement.Withdraw(deactivatedBy, now); }
        catch (InvalidOperationException)
        {
            return new AnnouncementResult(AnnouncementOutcome.InvalidState, announcement);
        }

        await _repo.SaveAsync(announcement, ct).ConfigureAwait(false);
        await _audit.WriteAsync("announcement.withdraw.done", deactivatedBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnouncementResult(AnnouncementOutcome.Ok, announcement);
    }

    /// <summary>İşçinin görəcəyi aktiv elanların siyahısı — store-scoping və visibility pəncərəsi tətbiq olunmuş.</summary>
    public async Task<IReadOnlyList<Announcement>> ListVisibleAsync(
        Guid tenantId, Guid? storeId, int visibilityDays,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var candidates = await _repo.ListActiveAsync(tenantId, storeId, now, visibilityDays, ct)
            .ConfigureAwait(false);

        // Domen qatında store-scope + visibility yenidən tətbiq — defense-in-depth.
        var visible = new List<Announcement>(candidates.Count);
        foreach (var a in candidates)
        {
            if (!a.IsActive) continue;
            if (!a.VisibleToStore(storeId)) continue;
            if (!a.IsWithinVisibilityWindow(now, visibilityDays)) continue;
            visible.Add(a);
        }
        return visible;
    }
}

public enum AnnouncementOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
}

public sealed record AnnouncementResult(AnnouncementOutcome Outcome, Announcement? Announcement);
