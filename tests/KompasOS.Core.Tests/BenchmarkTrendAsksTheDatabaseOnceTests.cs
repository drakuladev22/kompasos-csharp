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
/// TREND BÜTÜN PƏNCƏRƏNİ BİR SORĞUDA ALIR.
///
/// <para>
/// <b>Nə ölçüldü (2026-09-21).</b> «Filial Müqayisəsi» ekranında «Yenilə» ~6 saniyə
/// çəkirdi. Sorğunun özü canlı bazada <b>0.085 ms</b> idi — yəni iş bazada deyil,
/// gediş-gəlişdə. Trend 6 ayın hər birini AYRICA soruşurdu və hər çağırış öz
/// tenant-scoped sessiyasını açır (əlavə <c>set_config</c> gediş-gəlişi): ≈12 gediş-gəliş.
/// </para>
///
/// <para>
/// <b>Niyə sayı sabitləyən test.</b> Sürət ölçüsü (sekundomer) maşından və şəbəkədən
/// asılıdır, ona görə CI-də ya davamsız olur, ya da həddi elə boş qoyulur ki, reqressiyanı
/// buraxır. Sabit olan SORĞU SAYIdır: pəncərə neçə ay olursa olsun, provayder BİR dəfə
/// çağırılmalıdır. Kim isə döngəni geri qaytarsa bu qapı dərhal sınır.
/// </para>
/// </summary>
public class BenchmarkTrendAsksTheDatabaseOnceTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid S1 = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid S2 = new("44444444-4444-4444-4444-444444444444");

    [Fact]
    public async Task Six_month_trend_makes_one_provider_call()
    {
        var provider = new CountingProvider();
        var uc = MakeUc(provider);

        var points = await uc.TrendAsync(Tenant, Actor, BenchmarkMetric.FineCount, storeId: null, months: 6);

        Assert.Equal(6, points.Count);
        Assert.Equal(1, provider.BatchCalls);
        Assert.Equal(0, provider.PerMonthCalls);
    }

    /// <summary>
    /// Soruşulan pəncərə YARI-AÇIQdır: ilk ayın 1-dən cari aydan SONRAKI ayın 1-nə qədər.
    /// Bitiş daxil olsaydı növbəti ayın ilk günü də sayılardı — `BETWEEN` qüsurunun
    /// eynisi, bu dəfə C# tərəfində.
    /// </summary>
    [Fact]
    public async Task The_requested_window_is_half_open()
    {
        var provider = new CountingProvider();
        var uc = MakeUc(provider);

        await uc.TrendAsync(Tenant, Actor, BenchmarkMetric.FineCount, storeId: null, months: 6);

        // Saat 2026-03-15-i göstərir → cari ay mart; 6 ay = 2025-10 … 2026-03.
        Assert.Equal(new DateOnly(2025, 10, 1), provider.LastStart);
        Assert.Equal(new DateOnly(2026, 4, 1), provider.LastEnd);
    }

    /// <summary>
    /// Şəbəkə dəyəri HƏR AY üçün ayrıca hesablanır — bütün pəncərənin dəyərləri bir
    /// yerə yığılıb ortalanmır. Batch-ə keçəndə ən asan buraxılacaq səhv budur.
    /// </summary>
    [Fact]
    public async Task Network_value_is_computed_per_month_not_across_the_window()
    {
        var provider = new CountingProvider
        {
            Data =
            {
                [(S1, new DateOnly(2026, 2, 1))] = 2,
                [(S2, new DateOnly(2026, 2, 1))] = 4,
                [(S1, new DateOnly(2026, 3, 1))] = 10,
            },
        };
        var uc = MakeUc(provider);

        var points = await uc.TrendAsync(Tenant, Actor, BenchmarkMetric.FineCount, storeId: null, months: 6);

        // FineCount = Sum aqreqatı: fevral 2+4=6, mart 10, məlumatsız aylar null.
        Assert.Equal(6d, points.Single(p => p.PeriodLabel == "2026-02").Value);
        Assert.Equal(10d, points.Single(p => p.PeriodLabel == "2026-03").Value);
        Assert.Null(points.Single(p => p.PeriodLabel == "2025-11").Value);
    }

    /// <summary>
    /// Bir filial seçiləndə yalnız HƏMİN filialın həmin aydakı dəyəri götürülür.
    /// </summary>
    [Fact]
    public async Task A_single_store_trend_reads_only_that_store()
    {
        var provider = new CountingProvider
        {
            Data =
            {
                [(S1, new DateOnly(2026, 3, 1))] = 7,
                [(S2, new DateOnly(2026, 3, 1))] = 99,
            },
        };
        var uc = MakeUc(provider);

        var points = await uc.TrendAsync(Tenant, Actor, BenchmarkMetric.FineCount, storeId: S1, months: 6);

        Assert.Equal(7d, points.Single(p => p.PeriodLabel == "2026-03").Value);
    }

    private static MultiStoreBenchmarkUseCase MakeUc(IBenchmarkMetricProvider provider) =>
        new(provider, FakePerms.WithFlag(Permission.CanExportReports), new FakeClock(), new NoopAudit());

    /// <summary>
    /// Batch metodunu ÖZÜ implementasiya edir (defolt döngəni işlətmir) və hər iki
    /// yolun neçə dəfə çağırıldığını sayır.
    /// </summary>
    private sealed class CountingProvider : IBenchmarkMetricProvider
    {
        public int BatchCalls { get; private set; }
        public int PerMonthCalls { get; private set; }
        public DateOnly LastStart { get; private set; }
        public DateOnly LastEnd { get; private set; }
        public Dictionary<(Guid StoreId, DateOnly Month), double> Data { get; } = new();

        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid t, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string> { [S1] = "A", [S2] = "B" });

        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
            Guid t, BenchmarkMetric m, DateOnly s, DateOnly e, CancellationToken ct = default)
        {
            PerMonthCalls++;
            return Task.FromResult<IReadOnlyDictionary<Guid, double>>(new Dictionary<Guid, double>());
        }

        public Task<IReadOnlyDictionary<(Guid StoreId, DateOnly Month), double>> MetricValuesByMonthAsync(
            TenantScope tenantScope, BenchmarkMetric metric, DateOnly start, DateOnly end,
            CancellationToken ct = default)
        {
            BatchCalls++;
            LastStart = start;
            LastEnd = end;
            return Task.FromResult<IReadOnlyDictionary<(Guid, DateOnly), double>>(Data);
        }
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
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 8, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
