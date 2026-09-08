#pragma warning disable CS0618
using KompasOS.Core.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.WhatsNew;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.WhatsNew;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// <see cref="WhatsNewUseCase"/> invariantları: nəşr yalnız Root, fetch rol+rədd süzgəcindən
/// keçir, dismiss fərdidir (digər işçiyə təsir etmir).
/// </summary>
public class WhatsNewUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CeoUser = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid SellerUser = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// #61 — qapı ROL DEYİL, BAYRAQDIR. Əvvəl CEO sərt <c>actorRole != Root</c> yoxlaması ilə
    /// bloklanırdı, halbuki kataloq <c>can_publish_whats_new</c>-i məhz Root VƏ CEO-ya verir.
    /// İndi qapı bayrağa baxır: bayraq yoxdursa rədd edilir, VARSA CEO da nəşr edə bilir.
    /// </summary>
    [Fact]
    public async Task Publish_Bayraq_Yoxdursa_Rədd_Edilir()
    {
        var uc = new WhatsNewUseCase(
            new Repo(), new StaticClock(T0, TimeTrustLevel.ServerVerified),
            new CapturingDispatcher(), new NoopAudit(), new DenyAllPermissions());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.PublishAsync(Tenant, CeoUser, SystemRole.Ceo, "0.2.0", "Başlıq", "Kifayət qədər uzun mətn"));
    }

    [Fact]
    public async Task Publish_Bayraq_Varsa_CEO_Da_Nesr_Edir()
    {
        var uc = MakeUc(new Repo());
        var entry = await uc.PublishAsync(
            Tenant, CeoUser, SystemRole.Ceo, "0.2.0", "Başlıq", "Kifayət qədər uzun mətn");

        Assert.Equal("0.2.0", entry.VersionLabel);
    }

    /// <summary>Hər şeyə «yox» deyən qoşqu — bayraq qapısının işlədiyini sübut edir.</summary>
    private sealed class DenyAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task Publish_By_Root_Saves_And_Dispatches_Event()
    {
        var repo = new Repo();
        var dispatcher = new CapturingDispatcher();
        var uc = MakeUc(repo, dispatcher: dispatcher);

        var entry = await uc.PublishAsync(
            Tenant, Root, SystemRole.Root, "0.2.0", "Başlıq", "Kifayət qədər uzun mətn");

        Assert.NotNull(await repo.GetByIdAsync(Tenant, entry.Id));
        Assert.Contains(dispatcher.Dispatched, e => e is WhatsNewPublishedEvent);
    }

    [Fact]
    public async Task FetchForEmployee_Filters_By_Role()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        await uc.PublishAsync(Tenant, Root, SystemRole.Root, "0.2.0", "Hamıya", "Kifayət qədər uzun mətn");
        await uc.PublishAsync(Tenant, Root, SystemRole.Root, "0.3.0", "Yalnız CEO", "Kifayət qədər uzun mətn",
            targetRoles: new[] { SystemRole.Ceo });

        var forSeller = await uc.FetchForEmployeeAsync(Tenant, SellerUser, SystemRole.Seller);
        var forCeo = await uc.FetchForEmployeeAsync(Tenant, CeoUser, SystemRole.Ceo);

        Assert.Single(forSeller);
        Assert.Equal(2, forCeo.Count);
    }

    [Fact]
    public async Task Dismiss_Hides_Entry_Only_For_That_Employee()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var entry = await uc.PublishAsync(Tenant, Root, SystemRole.Root, "0.2.0", "Başlıq", "Kifayət qədər uzun mətn");

        await uc.DismissAsync(Tenant, entry.Id, SellerUser);

        var forSeller = await uc.FetchForEmployeeAsync(Tenant, SellerUser, SystemRole.Seller);
        var forCeo = await uc.FetchForEmployeeAsync(Tenant, CeoUser, SystemRole.Ceo);

        Assert.Empty(forSeller);
        Assert.Single(forCeo);
    }

    [Fact]
    public async Task Dismiss_Unknown_Entry_Throws()
    {
        var uc = MakeUc(new Repo());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.DismissAsync(Tenant, Guid.NewGuid(), SellerUser));
    }

    [Fact]
    public async Task Publish_With_Untrusted_Clock_Throws()
    {
        var uc = MakeUc(new Repo(), trust: TimeTrustLevel.Untrusted);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.PublishAsync(Tenant, Root, SystemRole.Root, "0.2.0", "Başlıq", "Kifayət qədər uzun mətn"));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static WhatsNewUseCase MakeUc(
        Repo repo, TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
        CapturingDispatcher? dispatcher = null)
    {
        return new WhatsNewUseCase(
            repo, new StaticClock(T0, trust), dispatcher ?? new CapturingDispatcher(), new NoopAudit(),
            AlwaysAllowPermissions.Instance);
    }

    private sealed class Repo : IWhatsNewRepository
    {
        private readonly ConcurrentDictionary<Guid, WhatsNewEntry> _entries = new();
        private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee), HashSet<Guid>> _dismissals = new();

        public Task SaveAsync(WhatsNewEntry entry, CancellationToken ct = default)
        {
            _entries[entry.Id] = entry;
            return Task.CompletedTask;
        }

        public Task<WhatsNewEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default) =>
            Task.FromResult(_entries.TryGetValue(entryId, out var e) ? e : null);

        public Task<IReadOnlyList<WhatsNewEntry>> ListActiveAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WhatsNewEntry>>(
                _entries.Values.Where(e => e.TenantId == tenantId && e.IsActive).ToList());

        public Task SaveDismissalAsync(Guid tenantId, Guid entryId, Guid employeeId, DateTimeOffset dismissedAt, CancellationToken ct = default)
        {
            var set = _dismissals.GetOrAdd((tenantId, employeeId), _ => new HashSet<Guid>());
            set.Add(entryId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlySet<Guid>> GetDismissedEntryIdsAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(
                _dismissals.TryGetValue((tenantId, employeeId), out var set) ? set : new HashSet<Guid>());
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class CapturingDispatcher : KompasOS.Core.Interfaces.IDomainEventDispatcher
    {
        public List<IDomainEvent> Dispatched { get; } = new();
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
        {
            Dispatched.AddRange(events);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
