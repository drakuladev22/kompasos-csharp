#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC kompasos11.md Faza 9A — <see cref="MultiStoreBenchmarkUseCase"/>.
/// Kritik invariantlar:
/// (1) can_export_reports tələb olunur;
/// (2) LowerIsBetter: cərimə sayında az olan filial birinci;
/// (3) HigherIsBetter: audit balında çox olan filial birinci;
/// (4) tək/sıfır filial → boş OutlierReport (sıfıra bölmə yoxdur);
/// (5) bütün dəyərlər eyni → σ=0 → boş outliers.
/// </summary>
public class MultiStoreBenchmarkUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid S1 = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid S2 = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid S3 = new("55555555-5555-5555-5555-555555555555");

    [Fact]
    public async Task Ranking_Blocked_Without_Permission()
    {
        var uc = MakeUc(canView: false, provider: new StubProvider());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.RankingAsync(Tenant, Actor, BenchmarkMetric.FineCount));
    }

    [Fact]
    public async Task Ranking_FineCount_LowerIsBetter_Ranks_Ascending()
    {
        var provider = new StubProvider
        {
            Stores = new Dictionary<Guid, string> { [S1] = "A", [S2] = "B", [S3] = "C" },
            Values = new Dictionary<Guid, double> { [S1] = 10, [S2] = 3, [S3] = 20 },
        };
        var uc = MakeUc(provider: provider);
        var rows = await uc.RankingAsync(Tenant, Actor, BenchmarkMetric.FineCount);
        Assert.Equal(new[] { S2, S1, S3 }, rows.Select(r => r.StoreId).ToArray());
    }

    [Fact]
    public async Task Ranking_AuditScore_HigherIsBetter_Ranks_Descending()
    {
        var provider = new StubProvider
        {
            Stores = new Dictionary<Guid, string> { [S1] = "A", [S2] = "B", [S3] = "C" },
            Values = new Dictionary<Guid, double> { [S1] = 60, [S2] = 90, [S3] = 75 },
        };
        var uc = MakeUc(provider: provider);
        var rows = await uc.RankingAsync(Tenant, Actor, BenchmarkMetric.AuditScore);
        Assert.Equal(new[] { S2, S3, S1 }, rows.Select(r => r.StoreId).ToArray());
    }

    [Fact]
    public async Task Outliers_SingleStore_Returns_Empty_No_DivByZero()
    {
        var provider = new StubProvider
        {
            Stores = new Dictionary<Guid, string> { [S1] = "A" },
            Values = new Dictionary<Guid, double> { [S1] = 10 },
        };
        var uc = MakeUc(provider: provider);
        var report = await uc.OutliersAsync(Tenant, Actor, BenchmarkMetric.FineCount);
        Assert.Empty(report.Outliers);
        Assert.Null(report.Mean);
    }

    [Fact]
    public async Task Outliers_AllEqual_Returns_Empty_Stdev_Zero()
    {
        var provider = new StubProvider
        {
            Stores = new Dictionary<Guid, string> { [S1] = "A", [S2] = "B", [S3] = "C" },
            Values = new Dictionary<Guid, double> { [S1] = 10, [S2] = 10, [S3] = 10 },
        };
        var uc = MakeUc(provider: provider);
        var report = await uc.OutliersAsync(Tenant, Actor, BenchmarkMetric.FineCount);
        Assert.Empty(report.Outliers);
        Assert.Equal(0.0, report.Stdev);
    }

    [Fact]
    public async Task Outliers_Detects_Store_2_Sigma_Away()
    {
        var provider = new StubProvider
        {
            Stores = new Dictionary<Guid, string> { [S1] = "A", [S2] = "B", [S3] = "C" },
            // Population stdev of [5,5,20]: mean=10, var=50, σ≈7.07. S3 (20) → 10/7.07≈1.41σ.
            // sigmaMultiplier=1.0 → S3 keçir; digərləri (5) hər ikisi də ≈0.71σ, keçmir.
            Values = new Dictionary<Guid, double> { [S1] = 5, [S2] = 5, [S3] = 20 },
        };
        var uc = MakeUc(provider: provider);
        var report = await uc.OutliersAsync(Tenant, Actor, BenchmarkMetric.FineCount, sigmaMultiplier: 1.0);
        Assert.Single(report.Outliers);
        Assert.Equal(S3, report.Outliers[0].StoreId);
        Assert.True(report.Outliers[0].AboveAverage);
    }

    private static MultiStoreBenchmarkUseCase MakeUc(bool canView = true, IBenchmarkMetricProvider? provider = null)
    {
        var perms = canView ? FakePerms.WithFlag(Permission.CanExportReports) : FakePerms.None();
        return new MultiStoreBenchmarkUseCase(
            provider ?? new StubProvider(),
            perms,
            new FakeClock(),
            new NoopAudit());
    }

    private sealed class StubProvider : IBenchmarkMetricProvider
    {
        public Dictionary<Guid, string> Stores { get; set; } = new();
        public Dictionary<Guid, double> Values { get; set; } = new();
        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid t, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(Stores);
        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(Guid t, BenchmarkMetric m, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, double>>(Values);
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _g;
        private FakePerms(HashSet<Permission> g) => _g = g;
        public static FakePerms None() => new(new());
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
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 8, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
