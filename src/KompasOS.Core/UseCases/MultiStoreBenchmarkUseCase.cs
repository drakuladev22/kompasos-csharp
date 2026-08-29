using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC kompasos11.md Faza 9A — Çox-Mağaza Benchmark Dashboard-ın DATA/MƏNTİQ qatı
/// (Python <c>multi_store_benchmark.py</c> köçürməsi).
/// <para>
/// <b>Qapı — <see cref="Permission.CanExportReports"/>:</b> yeni flag YARADILMAYIB.
/// «Şəbəkə-miqyaslı hesabat» kateqoriyasında olan hər şey EYNİ flag arxasındadır
/// (bax Python modul başlığı) — Store Manager/Kamera/Satıcı-nın SİYAHISINDA YOXDUR.
/// </para>
/// <para>
/// <b>«Ən yaxşı» istiqaməti metrikin ÖZÜNÜN tərifidir</b> — <see cref="BenchmarkMetricExtensions.LowerIsBetter"/>.
/// Sıralama qərarı burada <c>if metric == ...</c> zənciri yaratmır.
/// </para>
/// </summary>
public sealed class MultiStoreBenchmarkUseCase
{
    public const int DefaultTrendMonths = 6;
    public const double DefaultOutlierSigmaMultiplier = 2.0;

    private readonly IBenchmarkMetricProvider _provider;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public MultiStoreBenchmarkUseCase(
        IBenchmarkMetricProvider provider, IPermissionService permissions,
        IServerClock clock, IAuditLog audit)
    {
        _provider = provider; _permissions = permissions;
        _clock = clock; _audit = audit;
    }

    /// <summary>Bütün filialları metrikə görə ƏN YAXŞIDAN ƏN PİSƏ sıralayır.</summary>
    public async Task<IReadOnlyList<RankingRow>> RankingAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var moment = await RequireAsync(actorId, now, ct).ConfigureAwait(false);
        var (currentStart, currentEnd) = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime));
        var (prevStart, prevEnd) = MonthBounds(ShiftMonths(currentStart, -1));

        var stores = await _provider.ActiveStoresAsync(tenantId, ct).ConfigureAwait(false);
        var current = await _provider.MetricValuesAsync(tenantId, metric, currentStart, currentEnd, ct).ConfigureAwait(false);
        var previous = await _provider.MetricValuesAsync(tenantId, metric, prevStart, prevEnd, ct).ConfigureAwait(false);

        var entries = current
            .Where(kv => stores.ContainsKey(kv.Key))
            .Select(kv => (StoreId: kv.Key, Name: stores[kv.Key], Value: kv.Value))
            .ToList();

        entries.Sort((a, b) =>
            metric.LowerIsBetter()
                ? a.Value.CompareTo(b.Value)
                : b.Value.CompareTo(a.Value));

        var rows = new List<RankingRow>();
        for (var i = 0; i < entries.Count; i++)
        {
            var (id, name, value) = entries[i];
            var prev = previous.TryGetValue(id, out var pv) ? (double?)pv : null;
            rows.Add(new RankingRow(
                Rank: i + 1, StoreId: id, StoreName: name,
                Value: value, DisplayValue: FormatValue(value, metric),
                PreviousValue: prev, Trend: TrendOf(value, prev)));
        }
        return rows;
    }

    public async Task<StoreVsNetworkView> StoreVsNetworkAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric, Guid storeId,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var moment = await RequireAsync(actorId, now, ct).ConfigureAwait(false);
        var (start, end) = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime));
        var stores = await _provider.ActiveStoresAsync(tenantId, ct).ConfigureAwait(false);
        var values = await _provider.MetricValuesAsync(tenantId, metric, start, end, ct).ConfigureAwait(false);
        var network = values.Values.ToList();

        return new StoreVsNetworkView(
            Metric: metric,
            StoreId: storeId,
            StoreName: stores.TryGetValue(storeId, out var name) ? name : "—",
            StoreValue: values.TryGetValue(storeId, out var v) ? (double?)v : null,
            NetworkAverage: network.Count > 0 ? network.Average() : (double?)null,
            NetworkStoreCount: network.Count);
    }

    public async Task<IReadOnlyList<TrendPoint>> TrendAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        Guid? storeId = null, int months = DefaultTrendMonths,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var moment = await RequireAsync(actorId, now, ct).ConfigureAwait(false);
        if (months < 1) months = 1;

        var anchor = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime)).Start;
        var points = new List<TrendPoint>();
        for (var offset = months - 1; offset >= 0; offset--)
        {
            var monthStart = ShiftMonths(anchor, -offset);
            var monthEnd = ShiftMonths(monthStart, 1);
            var values = await _provider.MetricValuesAsync(tenantId, metric, monthStart, monthEnd, ct).ConfigureAwait(false);
            double? value = storeId is Guid s
                ? (values.TryGetValue(s, out var sv) ? (double?)sv : null)
                : NetworkValue(values, metric);
            points.Add(new TrendPoint($"{monthStart:yyyy-MM}", value));
        }
        return points;
    }

    /// <summary>Şəbəkə ortalamasından σ-hədddən kənar mağazalar. TƏK/SIFIR mağazada boş nəticə.</summary>
    public async Task<OutlierReport> OutliersAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        double sigmaMultiplier = DefaultOutlierSigmaMultiplier,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var moment = await RequireAsync(actorId, now, ct).ConfigureAwait(false);
        var (start, end) = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime));
        var stores = await _provider.ActiveStoresAsync(tenantId, ct).ConfigureAwait(false);
        var values = await _provider.MetricValuesAsync(tenantId, metric, start, end, ct).ConfigureAwait(false);

        var entries = values
            .Where(kv => stores.ContainsKey(kv.Key))
            .Select(kv => (StoreId: kv.Key, Name: stores[kv.Key], Value: kv.Value))
            .ToList();

        // «Ən azı iki nöqtə» statistik minimumdur.
        if (entries.Count < 2)
            return new OutlierReport(metric, null, null, sigmaMultiplier, Array.Empty<OutlierStore>());

        var raw = entries.Select(e => e.Value).ToList();
        var mean = raw.Average();
        var variance = raw.Sum(v => (v - mean) * (v - mean)) / raw.Count;
        var stdev = Math.Sqrt(variance);

        // Bütün dəyərlər eyni — sıfıra bölmə yoxdur.
        if (stdev == 0)
            return new OutlierReport(metric, mean, 0.0, sigmaMultiplier, Array.Empty<OutlierStore>());

        var outliers = entries
            .Where(e => Math.Abs(e.Value - mean) >= sigmaMultiplier * stdev)
            .Select(e => new OutlierStore(
                StoreId: e.StoreId, StoreName: e.Name, Value: e.Value,
                DeviationSigma: Math.Abs(e.Value - mean) / stdev,
                AboveAverage: e.Value > mean))
            .OrderByDescending(o => o.DeviationSigma)
            .ToList();

        return new OutlierReport(metric, mean, stdev, sigmaMultiplier, outliers);
    }

    private static double? NetworkValue(IReadOnlyDictionary<Guid, double> values, BenchmarkMetric metric)
    {
        if (values.Count == 0) return null;
        var numbers = values.Values.ToList();
        return metric.Aggregation() == NetworkAggregation.Sum ? numbers.Sum() : numbers.Average();
    }

    public static string FormatValue(double? value, BenchmarkMetric metric)
    {
        if (value is null) return "—";
        var v = value.Value;
        return metric switch
        {
            BenchmarkMetric.FineCount => $"{Math.Round(v)}",
            BenchmarkMetric.AttendanceRate => $"{v:F1}%",
            BenchmarkMetric.PointsBalance => $"{v:F1} xal",
            BenchmarkMetric.OvertimeHours => $"{v:F1} saat",
            BenchmarkMetric.TurnoverRisk => $"{v:F1} bal",
            BenchmarkMetric.AuditScore => $"{v:F1}%",
            _ => $"{v:F1}",
        };
    }

    private static TrendDirection TrendOf(double current, double? previous) =>
        previous is null ? TrendDirection.Flat
        : current > previous.Value ? TrendDirection.Up
        : current < previous.Value ? TrendDirection.Down
        : TrendDirection.Flat;

    private static (DateOnly Start, DateOnly End) MonthBounds(DateOnly reference)
    {
        var start = new DateOnly(reference.Year, reference.Month, 1);
        return (start, ShiftMonths(start, 1));
    }

    private static DateOnly ShiftMonths(DateOnly reference, int delta)
    {
        var total = reference.Year * 12 + (reference.Month - 1) + delta;
        var year = total / 12;
        var month = (total % 12) + 1;
        return new DateOnly(year, month, 1);
    }

    private async Task<DateTimeOffset> RequireAsync(Guid actorId, DateTimeOffset? now, CancellationToken ct)
    {
        var moment = now ?? (await _clock.NowAsync(ct).ConfigureAwait(false)).ServerTime;
        if (!await _permissions.HasPermissionAsync(actorId, Permission.CanExportReports, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("benchmark.view.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException("«can_export_reports» səlahiyyəti yoxdur.");
        }
        return moment;
    }
}

/// <summary>Benchmark metrik provayderi.
/// <remarks>Wave 10 B: köhnə imzalar [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface IBenchmarkMetricProvider
{
    /// <summary>Aktiv filiallar — <c>id → ad</c>. Say DATADAN gəlir, HARDCODE deyil.</summary>
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ActiveStoresAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    /// <summary><c>[start, end)</c> aralığında filial başına aqreqat dəyər.
    /// Məlumatı OLMAYAN filial dict-DƏ YOXDUR (sıfır DEYİL).</summary>
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
        Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
        TenantScope tenantScope, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return MetricValuesAsync(tenantScope?.TenantId ?? Guid.Empty, metric, start, end, ct);
#pragma warning restore CS0618
    }
}
