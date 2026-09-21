using KompasOS.Core.Domain.Policies;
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
    /// <summary><b>FALLBACK</b> — həqiqi mənbə <c>system_limits.BENCHMARK_TREND_MONTHS</c>.</summary>
    public const int DefaultTrendMonths = 6;
    /// <summary><b>FALLBACK</b> — həqiqi mənbə <c>BENCHMARK_OUTLIER_SIGMA_MULTIPLIER</c>.</summary>
    public const double DefaultOutlierSigmaMultiplier = 2.0;

    private readonly IBenchmarkMetricProvider _provider;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    private readonly ISystemLimits? _limits;

    /// <param name="limits">
    /// <c>BENCHMARK_TREND_MONTHS</c> və <c>BENCHMARK_OUTLIER_SIGMA_MULTIPLIER</c> mənbəyi.
    /// Opsionaldır — verilməsə sinif sabitləri FALLBACK kimi işləyir.
    /// </param>
    public MultiStoreBenchmarkUseCase(
        IBenchmarkMetricProvider provider, IPermissionService permissions,
        IServerClock clock, IAuditLog audit, ISystemLimits? limits = null)
    {
        _provider = provider; _permissions = permissions;
        _clock = clock; _audit = audit; _limits = limits;
    }

    /// <summary>
    /// Trend pəncərəsini <c>system_limits</c>-dən oxuyur (#79).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> yeganə çağıran (ekran) heç bir arqument ötürmürdü, yəni 6 ay
    /// və 2σ HƏMİŞƏ sabit qalırdı. Mövsümi biznesdə 6 ay çox uzundur, kiçik şəbəkədə isə
    /// 2σ demək olar heç bir kənarlaşma tapmır — hər ikisi müştəriyə görə dəyişməlidir.
    /// </para>
    /// </summary>
    private async Task<int> ResolveTrendMonthsAsync(TenantScope scope, CancellationToken ct)
    {
        if (_limits is null) return DefaultTrendMonths;
        var raw = await _limits.GetIntAsync(scope, SystemLimitKey.BenchmarkTrendMonths, ct)
            .ConfigureAwait(false);
        // 1–36 ay: sıfır pəncərə heç nə qaytarmaz, 3 ildən uzunu isə mənasız yükdür.
        return raw is > 0 and <= 36 ? raw : DefaultTrendMonths;
    }

    /// <summary>Kənarlaşma həddi (σ vuruğu) — eyni səbəblə Root parametridir.</summary>
    private async Task<double> ResolveSigmaAsync(TenantScope scope, CancellationToken ct)
    {
        if (_limits is null) return DefaultOutlierSigmaMultiplier;
        var raw = (double)await _limits
            .GetDecimalAsync(scope, SystemLimitKey.BenchmarkOutlierSigmaMultiplier, ct)
            .ConfigureAwait(false);
        // 0.5–5σ: sıfır hər filialı «kənarlaşma» sayardı, 5σ-dan yuxarısı isə heç birini.
        return raw is >= 0.5 and <= 5.0 ? raw : DefaultOutlierSigmaMultiplier;
    }

    /// <summary>Bütün filialları metrikə görə ƏN YAXŞIDAN ƏN PİSƏ sıralayır.
    /// <para>
    /// <b>Batch D — Wave 12 D7 StoreScope integration (XÜSUSİ):</b> Benchmark ADI ÜSTÜNDƏ
    /// çoxmağazalıdır — <see cref="StoreScope"/> mütləq <see cref="StoreScopeCategory.AllStores"/>
    /// olmalıdır. Store Manager (ForStores) və ya Camera Operator (SingleStore) benchmark
    /// hesabatına girə bilməz; başqa cür qism-görünüş rəqəm-mənasız olardı (bir mağaza
    /// «şəbəkə ortalamasının kənarında» hesab-ı verə bilməz — özü ilə müqayisə olur).
    /// Method arg — <c>can_export_reports</c> flag Store Manager-a defolt verilmir, amma
    /// scope yoxlaması bunu STRUKTURAL edir (SEC-004 kompensasiyası).
    /// </para></summary>
    public async Task<IReadOnlyList<RankingRow>> RankingAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        RequireAllStores(actorStoreScope, "benchmark.ranking");
        return await RankingInternalAsync(tenantId, actorId, metric, now, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D7: StoreScope overload istifadə et — benchmark AllStores mütləq tələbdir.")]
    public Task<IReadOnlyList<RankingRow>> RankingAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        DateTimeOffset? now = null, CancellationToken ct = default) =>
        RankingInternalAsync(tenantId, actorId, metric, now, ct);

    private async Task<IReadOnlyList<RankingRow>> RankingInternalAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        DateTimeOffset? now, CancellationToken ct)
    {
        var moment = await RequireAsync(TenantScope.Create(tenantId), actorId, now, ct).ConfigureAwait(false);
        var (currentStart, currentEnd) = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime));
        var (prevStart, prevEnd) = MonthBounds(ShiftMonths(currentStart, -1));

        var scope = TenantScope.Create(tenantId);
        var stores = await _provider.ActiveStoresAsync(scope, ct).ConfigureAwait(false);
        var current = await _provider.MetricValuesAsync(scope, metric, currentStart, currentEnd, ct).ConfigureAwait(false);
        var previous = await _provider.MetricValuesAsync(scope, metric, prevStart, prevEnd, ct).ConfigureAwait(false);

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
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, BenchmarkMetric metric, Guid storeId,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        RequireAllStores(actorStoreScope, "benchmark.store_vs_network");
        return await StoreVsNetworkInternalAsync(tenantId, actorId, metric, storeId, now, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D7: StoreScope overload istifadə et — benchmark AllStores mütləq tələbdir.")]
    public Task<StoreVsNetworkView> StoreVsNetworkAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric, Guid storeId,
        DateTimeOffset? now = null, CancellationToken ct = default) =>
        StoreVsNetworkInternalAsync(tenantId, actorId, metric, storeId, now, ct);

    private async Task<StoreVsNetworkView> StoreVsNetworkInternalAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric, Guid storeId,
        DateTimeOffset? now, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        var moment = await RequireAsync(scope, actorId, now, ct).ConfigureAwait(false);

        var (start, end) = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime));
        var stores = await _provider.ActiveStoresAsync(scope, ct).ConfigureAwait(false);
        var values = await _provider.MetricValuesAsync(scope, metric, start, end, ct).ConfigureAwait(false);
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
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        Guid? storeId = null, int months = DefaultTrendMonths,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        RequireAllStores(actorStoreScope, "benchmark.trend");
        return await TrendInternalAsync(tenantId, actorId, metric, storeId, months, now, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D7: StoreScope overload istifadə et — benchmark AllStores mütləq tələbdir.")]
    public Task<IReadOnlyList<TrendPoint>> TrendAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        Guid? storeId = null, int months = DefaultTrendMonths,
        DateTimeOffset? now = null, CancellationToken ct = default) =>
        TrendInternalAsync(tenantId, actorId, metric, storeId, months, now, ct);

    private async Task<IReadOnlyList<TrendPoint>> TrendInternalAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        Guid? storeId, int months,
        DateTimeOffset? now, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        var moment = await RequireAsync(scope, actorId, now, ct).ConfigureAwait(false);

        // #79 — çağıran açıq dəyər verməyibsə Root parametri işləyir. Əvvəl 6 ay
        // HƏMİŞƏ sabit qalırdı: yeganə ekran heç bir arqument ötürmürdü.
        if (months == DefaultTrendMonths)
            months = await ResolveTrendMonthsAsync(scope, ct).ConfigureAwait(false);
        if (months < 1) months = 1;

        var anchor = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime)).Start;
        var windowStart = ShiftMonths(anchor, -(months - 1));
        var windowEnd = ShiftMonths(anchor, 1);

        // BÜTÜN pəncərə BİR sorğuda. Əvvəl hər ay ayrıca soruşulurdu — 6 ay ≈ 12
        // gediş-gəliş və «Yenilə» ~6 saniyə. Bax `MetricValuesByMonthAsync` şərhi.
        var byMonth = await _provider
            .MetricValuesByMonthAsync(scope, metric, windowStart, windowEnd, ct).ConfigureAwait(false);

        var points = new List<TrendPoint>();
        for (var offset = months - 1; offset >= 0; offset--)
        {
            var monthStart = ShiftMonths(anchor, -offset);
            double? value;
            if (storeId is Guid s)
            {
                value = byMonth.TryGetValue((s, monthStart), out var sv) ? sv : null;
            }
            else
            {
                // Şəbəkə dəyəri həmin AYIN filial dəyərlərindən hesablanır — əvvəlki
                // davranışla eyni, sadəcə mənbə artıq tək sorğunun nəticəsidir.
                var monthValues = byMonth
                    .Where(kv => kv.Key.Month == monthStart)
                    .ToDictionary(kv => kv.Key.StoreId, kv => kv.Value);
                value = NetworkValue(monthValues, metric);
            }
            points.Add(new TrendPoint($"{monthStart:yyyy-MM}", value));
        }
        return points;
    }

    /// <summary>Şəbəkə ortalamasından σ-hədddən kənar mağazalar. TƏK/SIFIR mağazada boş nəticə.</summary>
    public async Task<OutlierReport> OutliersAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        double sigmaMultiplier = DefaultOutlierSigmaMultiplier,
        DateTimeOffset? now = null, CancellationToken ct = default)
    {
        RequireAllStores(actorStoreScope, "benchmark.outliers");
        return await OutliersInternalAsync(tenantId, actorId, metric, sigmaMultiplier, now, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D7: StoreScope overload istifadə et — benchmark AllStores mütləq tələbdir.")]
    public Task<OutlierReport> OutliersAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        double sigmaMultiplier = DefaultOutlierSigmaMultiplier,
        DateTimeOffset? now = null, CancellationToken ct = default) =>
        OutliersInternalAsync(tenantId, actorId, metric, sigmaMultiplier, now, ct);

    /// <summary>D7 XÜSUSİ scope qaydası — benchmark ADI ÜSTÜNDƏ çoxmağazalıdır, tək-mağaza
    /// scope-u ilə çağırılmamalıdır. <see cref="StoreScopeViolationException"/> atır ki, audit
    /// pipeline eyni struktur-critical channel-ə düşsün.</summary>
    private static void RequireAllStores(StoreScope actorStoreScope, string operation)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (actorStoreScope.Category == StoreScopeCategory.AllStores) return;
        // Benchmark üçün "attempted" store konkret bir ID deyil — scope-un öz elementindən
        // birini nümunə olaraq götürürük ki, exception message anlamlı olsun (audit-də
        // Category=ForStores/SingleStore + yaranan ID-nin son 4 hex-i görünür).
        var attempted = System.Linq.Enumerable.First(actorStoreScope.StoreIds);
        throw new StoreScopeViolationException(actorStoreScope, attempted, operation);
    }

    private async Task<OutlierReport> OutliersInternalAsync(
        Guid tenantId, Guid actorId, BenchmarkMetric metric,
        double sigmaMultiplier,
        DateTimeOffset? now, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        var moment = await RequireAsync(scope, actorId, now, ct).ConfigureAwait(false);

        // #79 — σ vuruğu çağıran açıq dəyər verməyibsə Root parametrindən gəlir.
        // Yeganə ekran heç bir arqument ötürmürdü, yəni 2σ HƏMİŞƏ sabit qalırdı.
        if (Math.Abs(sigmaMultiplier - DefaultOutlierSigmaMultiplier) < 1e-9)
            sigmaMultiplier = await ResolveSigmaAsync(scope, ct).ConfigureAwait(false);

        var (start, end) = MonthBounds(DateOnly.FromDateTime(moment.UtcDateTime));
        var stores = await _provider.ActiveStoresAsync(scope, ct).ConfigureAwait(false);
        var values = await _provider.MetricValuesAsync(scope, metric, start, end, ct).ConfigureAwait(false);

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

    // Wave 7 audit tenant izolyasiyası: çağıran metodda tenant əlçatandır — auditScope param kimi ötürülür
    // (əvvəl köməkçi metod Root yazırdı və rədd/permission-denied sətrləri tenant_id NULL düşürdü).
    private async Task<DateTimeOffset> RequireAsync(TenantScope auditScope, Guid actorId, DateTimeOffset? now, CancellationToken ct)
    {
        var moment = now ?? (await _clock.NowAsync(ct).ConfigureAwait(false)).ServerTime;
        if (!await _permissions.HasPermissionAsync(TenantScope.Root, actorId, Permission.CanExportReports, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("benchmark.view.denied", actorId, auditScope, ct).ConfigureAwait(false);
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

    /// <summary>
    /// <c>[start, end)</c> aralığı AY-AY: <c>(filial, ayın 1-i) → dəyər</c>.
    /// Məlumatı olmayan (filial, ay) cütü dict-də YOXDUR (sıfır DEYİL).
    ///
    /// <para>
    /// <b>Niyə ayrıca metod.</b> Trend ekranı 6 ay göstərir və əvvəl hər ayı AYRICA
    /// soruşurdu. Ölçüldü: sorğunun özü 0.085 ms, lakin hər çağırış öz tenant-scoped
    /// sessiyasını açır (əlavə <c>set_config</c> gediş-gəlişi), yəni 6 ay ≈ 12 gediş-gəliş
    /// və «Yenilə» ~6 saniyə çəkirdi. İş bazada deyil, gediş-gəlişdə idi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə paralel deyil.</b> 6 sorğunu eyni anda buraxmaq da sürətləndirərdi, lakin
    /// pooler <b>sessiya rejimindədir</b> (<c>pool_size = 15</c>) — bir ekran 6 bağlantı
    /// tutsaydı çox-mağazalı şəbəkədə bağlantı tükənərdi. Bir sorğu bu riski ümumiyyətlə
    /// yaratmır.
    /// </para>
    ///
    /// <para>
    /// <b>Defolt implementasiya köhnə davranışdır</b> — ayları bir-bir soruşur. Yeni
    /// provayder (test ikiliyi, yaddaş provayderi) yazan hər kəsi dərhal yeniləməyə
    /// məcbur etməmək üçün; sürət qazancı yalnız override edən provayderdədir.
    /// </para>
    /// </summary>
    async Task<IReadOnlyDictionary<(Guid StoreId, DateOnly Month), double>> MetricValuesByMonthAsync(
        TenantScope tenantScope, BenchmarkMetric metric, DateOnly start, DateOnly end,
        CancellationToken ct = default)
    {
        var result = new Dictionary<(Guid, DateOnly), double>();
        for (var month = FirstOfMonth(start); month < end; month = AddMonth(month, 1))
        {
            var next = AddMonth(month, 1);
            var values = await MetricValuesAsync(tenantScope, metric, month, next, ct).ConfigureAwait(false);
            foreach (var (storeId, value) in values) result[(storeId, month)] = value;
        }
        return result;
    }

    private static DateOnly FirstOfMonth(DateOnly reference) => new(reference.Year, reference.Month, 1);

    private static DateOnly AddMonth(DateOnly reference, int delta)
    {
        var total = reference.Year * 12 + (reference.Month - 1) + delta;
        return new DateOnly(total / 12, (total % 12) + 1, 1);
    }
}
