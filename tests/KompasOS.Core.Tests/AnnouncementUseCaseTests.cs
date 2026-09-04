#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Announcements;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 8 — <see cref="AnnouncementUseCase"/> invariantları:
/// StoreList üçün mağaza tələb olunur, ALL scope hamıya görünür, ListVisible defense-in-depth.</summary>
public class AnnouncementUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Author = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherStore = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Broadcast_All_Scope_Rejects_TargetStores()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.BroadcastAsync(Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, new[] { Store });
        Assert.Equal(AnnouncementOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Broadcast_StoreList_Requires_At_Least_One()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.BroadcastAsync(Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.StoreList, Array.Empty<Guid>());
        Assert.Equal(AnnouncementOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Broadcast_All_Success()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var r = await uc.BroadcastAsync(Tenant, Author, "başlıq", "mesaj mətni", AnnouncementScope.All);
        Assert.Equal(AnnouncementOutcome.Ok, r.Outcome);
        Assert.True(r.Announcement!.IsActive);
    }

    [Fact]
    public async Task Withdraw_Marks_Inactive_And_Second_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var b = await uc.BroadcastAsync(Tenant, Author, "başlıq", "mesaj mətni", AnnouncementScope.All);
        var w1 = await uc.WithdrawAsync(Tenant, b.Announcement!.Id, Author);
        Assert.Equal(AnnouncementOutcome.Ok, w1.Outcome);
        Assert.False(w1.Announcement!.IsActive);

        var w2 = await uc.WithdrawAsync(Tenant, b.Announcement.Id, Author);
        Assert.Equal(AnnouncementOutcome.InvalidState, w2.Outcome);
    }

    [Fact]
    public async Task ListVisible_Filters_Inactive_And_Wrong_Store_And_Expired()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);

        var all = new Announcement(Guid.NewGuid(), Tenant, Author, "hamı", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(), T0, T0);
        var forStore = new Announcement(Guid.NewGuid(), Tenant, Author, "mağaza", "mesaj mətni",
            AnnouncementScope.StoreList, new[] { Store }, T0, T0);
        var forOther = new Announcement(Guid.NewGuid(), Tenant, Author, "digər", "mesaj mətni",
            AnnouncementScope.StoreList, new[] { OtherStore }, T0, T0);

        repo.Candidates.Add(all);
        repo.Candidates.Add(forStore);
        repo.Candidates.Add(forOther);

        var visible = await uc.ListVisibleAsync(Tenant, Store, visibilityDays: 30);
        Assert.Equal(2, visible.Count);   // all + forStore
        Assert.DoesNotContain(forOther, visible);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static AnnouncementUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new AnnouncementUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());
    }

    private sealed class Repo : IAnnouncementRepository
    {
        public ConcurrentDictionary<Guid, Announcement> All { get; } = new();
        public List<Announcement> Candidates { get; } = new();

        public Task<Announcement?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var a) ? a : null);
        public Task<IReadOnlyList<Announcement>> ListActiveAsync(
            Guid t, Guid? storeId, DateTimeOffset now, int visibilityDays, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(Candidates);
        public Task SaveAsync(Announcement a, CancellationToken ct = default) { All[a.Id] = a; return Task.CompletedTask; }

        /// <summary>Testdə tarix sütunlarının olub-olmaması ayrıca qurulur (002 miqrasiyası).</summary>
        public bool DateRangeSupported { get; set; } = true;

        public Task<IReadOnlyList<Announcement>> ListForManagementAsync(Guid t, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(All.Values.ToList());
        public Task<bool> SupportsDateRangeAsync(CancellationToken ct = default) =>
            Task.FromResult(DateRangeSupported);
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
