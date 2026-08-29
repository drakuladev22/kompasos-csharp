using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 12 D7: MultiStoreBenchmarkUseCase XÜSUSİ StoreScope tələbi.
// Adı üstündə çoxmağazalı — StoreScope MÜTLƏQ AllStores olmalıdır. Tək-mağaza
// (ForStores/SingleStore) scope-u ilə çağırılsa StoreScopeViolationException atılır.
#pragma warning disable CS0618

public class MultiStoreBenchmarkStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d700");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d700");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d700");
    private static readonly Guid Store2 = new("22222222-0000-0000-0000-00000000d700");

    [Fact]
    public async Task AllStores_HR_ranking_çağırışı_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var rows = await uc.RankingAsync(scope, Tenant, Actor, BenchmarkMetric.FineCount);

        Assert.NotNull(rows);
    }

    [Fact]
    public async Task ForStores_Store_Manager_ranking_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RankingAsync(scope, Tenant, Actor, BenchmarkMetric.FineCount));

        Assert.Equal("benchmark.ranking", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_Camera_Operator_outliers_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.OutliersAsync(scope, Tenant, Actor, BenchmarkMetric.FineCount));

        Assert.Equal("benchmark.outliers", ex.Operation);
    }

    [Fact]
    public async Task ForStores_trend_və_storeVsNetwork_də_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1, Store2 });

        var ex1 = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.TrendAsync(scope, Tenant, Actor, BenchmarkMetric.AttendanceRate));
        Assert.Equal("benchmark.trend", ex1.Operation);

        var ex2 = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.StoreVsNetworkAsync(scope, Tenant, Actor, BenchmarkMetric.AttendanceRate, Store1));
        Assert.Equal("benchmark.store_vs_network", ex2.Operation);
    }

    private static MultiStoreBenchmarkUseCase MakeUc() =>
        new(new StubProvider(), FakePerms.WithFlag(Permission.CanExportReports), new FakeClock(), new NoopAudit());

    private sealed class StubProvider : IBenchmarkMetricProvider
    {
        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>
            {
                [Store1] = "A", [Store2] = "B",
            });
        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
            Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, double>>(new Dictionary<Guid, double>
            {
                [Store1] = 5, [Store2] = 10,
            });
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
