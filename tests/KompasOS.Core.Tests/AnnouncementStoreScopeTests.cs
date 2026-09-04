using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Announcements;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: AnnouncementUseCase StoreScope integration.
// targetStoreIds boşdursa (tenant-broadcast) AllStores; verilibsə hər sid scope-da olmalıdır.
#pragma warning disable CS0618

public class AnnouncementStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d860");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d860");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d860");
    private static readonly Guid Author = new("bbbbbbbb-0000-0000-0000-00000000d860");

    [Fact]
    public async Task AllStores_tenant_broadcast_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var r = await uc.BroadcastAsync(scope, Tenant, Author, "başlıq", "gövdə mətni burada", AnnouncementScope.All);

        Assert.Equal(AnnouncementOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_tenant_broadcast_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.BroadcastAsync(scope, Tenant, Author, "başlıq", "gövdə mətni burada", AnnouncementScope.All));

        Assert.Equal("announcement.broadcast", ex.Operation);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_broadcast_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var r = await uc.BroadcastAsync(scope, Tenant, Author, "başlıq", "gövdə mətni burada",
            AnnouncementScope.StoreList, new[] { ManagerStore });

        Assert.Equal(AnnouncementOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_target_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.BroadcastAsync(scope, Tenant, Author, "başlıq", "gövdə mətni burada",
                AnnouncementScope.StoreList, new[] { OtherStore }));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
    }

    private static AnnouncementUseCase MakeUc() =>
        new(new StubRepo(), new FakeClock(), new NoopEvents(), new NoopAudit());

    private sealed class StubRepo : IAnnouncementRepository
    {
        public Task<Announcement?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
            Task.FromResult<Announcement?>(null);
        public Task<IReadOnlyList<Announcement>> ListActiveAsync(Guid tenantId, Guid? storeId, DateTimeOffset now, int visibilityDays, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(Array.Empty<Announcement>());
        public Task SaveAsync(Announcement a, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Announcement>> ListForManagementAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(Array.Empty<Announcement>());
        public Task<bool> SupportsDateRangeAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
