using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: ExecutiveDigestUseCase XÜSUSİ StoreScope tələbi.
// İcra xülasəsi tenant-in şəbəkə göstəriciləridir — AllStores mütləq.
#pragma warning disable CS0618

public class ExecutiveDigestStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d850");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d850");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d850");

    [Fact]
    public async Task AllStores_List_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var result = await uc.ListForManagementAsync(scope, Tenant, Actor);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task ForStores_List_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ListForManagementAsync(scope, Tenant, Actor));

        Assert.Equal("digest.list", ex.Operation);
    }

    [Fact]
    public async Task SingleStore_Configure_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ConfigureAsync(scope, Tenant, Actor, "CEO", DigestFrequency.Weekly, new List<DigestMetric> { DigestMetric.FineCount }));

        Assert.Equal("digest.configure", ex.Operation);
    }

    [Fact]
    public async Task ForStores_Deactivate_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.DeactivateAsync(scope, Tenant, Actor, Guid.NewGuid()));

        Assert.Equal("digest.deactivate", ex.Operation);
    }

    private static ExecutiveDigestUseCase MakeUc() =>
        new(new StubRepo(), new StubProvider(), new StubNotifier(),
            FakePerms.WithFlag(Permission.CanConfigureExecutiveDigest), new FakeClock(), new NoopAudit());

    private sealed class StubRepo : IExecutiveDigestRepository
    {
        public Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ExecutiveDigestConfig>>(Array.Empty<ExecutiveDigestConfig>());
        public Task<ExecutiveDigestConfig> SaveAsync(ExecutiveDigestConfig entry, CancellationToken ct = default) =>
            Task.FromResult(entry);
        public Task DeactivateAsync(Guid tenantId, Guid configId, Guid changedBy, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkSentAsync(Guid tenantId, Guid configId, DateTimeOffset sentAt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubProvider : IDigestMetricProvider
    {
        public Task<string> MetricValueAsync(Guid tenantId, DigestMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default) =>
            Task.FromResult("0");
    }

    private sealed class StubNotifier : IDigestNotifier
    {
        public Task DeliverAsync(Guid tenantId, ExecutiveDigestConfig config, DateOnly ps, DateOnly pe, IReadOnlyList<string> lines, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _g;
        private FakePerms(HashSet<Permission> g) => _g = g;
        public static FakePerms WithFlag(Permission p) => new(new HashSet<Permission> { p });
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) =>
            Task.FromResult(_g.Contains(PermissionCatalog.FromDbKey(key)));
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
