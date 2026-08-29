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

    /// <summary>
    /// Elan yayır.
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration:</b> hədəf mağazalar (<paramref name="targetStoreIds"/>)
    /// verilibsə, aktorun scope-u HAMISINI əhatə etməlidir — Store Manager öz mağazasından
    /// kənar mağazaya elan yaya bilməz. Boş/null siyahı (tenant-səviyyəli broadcast) üçün
    /// <see cref="StoreScopeCategory.AllStores"/> tələb olunur — Store Manager öz mağazasına
    /// yönəldilmiş elanı bilərəkdən <c>targetStoreIds=[myStore]</c> ilə göndərməlidir.
    /// </para>
    /// </summary>
    public async Task<AnnouncementResult> BroadcastAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (targetStoreIds is null || targetStoreIds.Count == 0)
        {
            // Tenant-səviyyəli broadcast — hər mağaza görəcək, ona görə AllStores mütləq.
            actorStoreScope.AssertAllStores("announcement.broadcast");
        }
        else
        {
            foreach (var sid in targetStoreIds)
                actorStoreScope.Assert(sid, "announcement.broadcast");
        }
        return await BroadcastInternalAsync(tenantId, createdBy, titleAz, message, scope, targetStoreIds, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — elan hədəf mağaza scope check tələb edir.")]
    public Task<AnnouncementResult> BroadcastAsync(
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds = null,
        CancellationToken ct = default) =>
        BroadcastInternalAsync(tenantId, createdBy, titleAz, message, scope, targetStoreIds, ct);

    private async Task<AnnouncementResult> BroadcastInternalAsync(
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds,
        CancellationToken ct)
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

    /// <summary>Admin elanı geri çəkir — sətir SİLİNMİR.
    /// <para>Wave 13 D9: elanın hədəf mağazaları scope-da olmalıdır — cross-store withdraw qadağan.</para>
    /// </summary>
    public async Task<AnnouncementResult> WithdrawAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, announcementId, ct).ConfigureAwait(false);
        if (loaded is null) return new AnnouncementResult(AnnouncementOutcome.NotFound, null);
        if (loaded.TargetStoreIds.Count == 0)
            actorStoreScope.AssertAllStores("announcement.withdraw");
        else
            foreach (var sid in loaded.TargetStoreIds)
                actorStoreScope.Assert(sid, "announcement.withdraw");
        return await WithdrawInternalAsync(tenantId, announcementId, deactivatedBy, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — elan geri-çəkmə scope check tələb edir.")]
    public Task<AnnouncementResult> WithdrawAsync(
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct = default) =>
        WithdrawInternalAsync(tenantId, announcementId, deactivatedBy, ct);

    private async Task<AnnouncementResult> WithdrawInternalAsync(
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct)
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
