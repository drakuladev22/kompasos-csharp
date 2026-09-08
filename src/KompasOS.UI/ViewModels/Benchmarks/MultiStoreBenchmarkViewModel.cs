using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace KompasOS.UI.ViewModels.Benchmarks;

/// <summary>
/// SPEC kompasos11.md Faza 9A — Çox-Mağaza Benchmark Dashboard.
/// <para>
/// Reytinq + outlier + 6-aylıq trend. «Ən yaxşı» istiqaməti metrikin ÖZÜNÜN tərifidir
/// (BenchmarkMetricExtensions.LowerIsBetter) — VM if-zənciri qurmur.
/// </para>
/// </summary>
public partial class MultiStoreBenchmarkViewModel : ObservableObject
{
    private readonly MultiStoreBenchmarkUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<MultiStoreBenchmarkViewModel> _log;

    public ObservableCollection<RankingRowVm> Rankings { get; } = new();
    public ObservableCollection<OutlierRow> Outliers { get; } = new();

    /// <summary>
    /// Y-18 — metrik dəyişəndə üç sorğu paralel gedir. Köhnəlmiş nəticə burada mağaza
    /// reytinqini SƏHV metrikin dəyərləri ilə göstərərdi (başlıq bir metrik, sütunlar başqa) —
    /// filial müqayisəsi bu ekranda menecer qiymətləndirməsinə əsas olur.
    /// </summary>
    private readonly LoadGeneration _loads = new();
    public IReadOnlyList<BenchmarkMetric> MetricChoices { get; } = new[]
    {
        BenchmarkMetric.FineCount, BenchmarkMetric.AttendanceRate, BenchmarkMetric.PointsBalance,
        BenchmarkMetric.OvertimeHours, BenchmarkMetric.TurnoverRisk, BenchmarkMetric.AuditScore
    };

    [ObservableProperty] private BenchmarkMetric _metric = BenchmarkMetric.FineCount;
    [ObservableProperty] private ISeries[] _rankingSeries = Array.Empty<ISeries>();
    [ObservableProperty] private ISeries[] _trendSeries = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] _rankingXAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private Axis[] _rankingYAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private Axis[] _trendXAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private Axis[] _trendYAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private string _headline = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public MultiStoreBenchmarkViewModel(
        MultiStoreBenchmarkUseCase useCase,
        ICurrentActorContext actor,
        ILogger<MultiStoreBenchmarkViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public Task LoadAsync() => LoadInternalAsync();

    partial void OnMetricChanged(BenchmarkMetric value) => _ = LoadInternalAsync();

    [RelayCommand]
    private async Task RefreshAsync() => await LoadInternalAsync();

    private async Task LoadInternalAsync()
    {
        var load = _loads.Begin();
        try
        {
            IsBusy = true;
            StatusMessage = "Metrik yüklənir…";
            // Metrik SORĞUDAN ƏVVƏL sabitlənir: üç sorğu da eyni metrikə aid olmalıdır,
            // yoxsa reytinq bir metrikin, trend başqasının olardı.
            var metric = Metric;
            var ranking = await _useCase.RankingAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, metric);
            var outliers = await _useCase.OutliersAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, metric);
            var trend = await _useCase.TrendAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, metric);

            // Y-18: gözləmə müddətində istifadəçi metriki dəyişibsə bu nəticə köhnəlib.
            if (load.IsStale) return;

            Rankings.Clear();
            foreach (var r in ranking) Rankings.Add(new RankingRowVm(r, metric));

            Outliers.Clear();
            foreach (var o in outliers.Outliers) Outliers.Add(new OutlierRow(o, metric));

            var labels = ranking.Select(r => r.StoreName).ToArray();
            var values = ranking.Select(r => r.Value).ToArray();
            RankingSeries = new ISeries[]
            {
                new ColumnSeries<double>
                {
                    Values = values,
                    Fill = new SolidColorPaint(SKColor.Parse("#DFFF4F")),
                    Name = metric.LabelAz()
                }
            };
            RankingXAxes = new[] { new Axis { Labels = labels, LabelsRotation = 30, TextSize = 11, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };
            RankingYAxes = new[] { new Axis { TextSize = 11, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };

            var trendLabels = trend.Select(t => t.PeriodLabel).ToArray();
            var trendValues = trend.Select(t => t.Value ?? double.NaN).ToArray();
            TrendSeries = new ISeries[]
            {
                new LineSeries<double>
                {
                    Values = trendValues,
                    Stroke = new SolidColorPaint(SKColor.Parse("#2DD4BF")) { StrokeThickness = 2 },
                    Fill = null,
                    Name = "Şəbəkə trendi"
                }
            };
            TrendXAxes = new[] { new Axis { Labels = trendLabels, TextSize = 11, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };
            TrendYAxes = new[] { new Axis { TextSize = 11, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };

            Headline = outliers.Mean is double m
                ? $"Ortalama {MultiStoreBenchmarkUseCase.FormatValue(m, metric)} • σ {outliers.Stdev:F2} • {Outliers.Count} outlier"
                : "Statistika üçün ən az iki mağaza lazımdır.";
            StatusMessage = $"{Rankings.Count} mağaza, metrik: {metric.LabelAz()}.";
        }
        catch (UnauthorizedAccessException uex) { if (!load.IsStale) StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Benchmark yüklənmədi");
            if (!load.IsStale) StatusMessage = UserFacingError.Describe(ex);
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }
}

public sealed class RankingRowVm
{
    public RankingRowVm(RankingRow r, BenchmarkMetric metric)
    {
        Row = r;
        DisplayValue = r.DisplayValue;
        PreviousDisplay = r.PreviousValue is double pv
            ? MultiStoreBenchmarkUseCase.FormatValue(pv, metric)
            : "—";
        TrendIcon = r.Trend switch
        {
            TrendDirection.Up => "ArrowUpBold",
            TrendDirection.Down => "ArrowDownBold",
            _ => "ArrowRightBold",
        };
        TrendColor = (r.Trend, metric.LowerIsBetter()) switch
        {
            (TrendDirection.Up, true) => "State.Danger",
            (TrendDirection.Down, true) => "State.Success",
            (TrendDirection.Up, false) => "State.Success",
            (TrendDirection.Down, false) => "State.Danger",
            _ => "Text.Secondary",
        };
    }
    public RankingRow Row { get; }
    public string DisplayValue { get; }
    public string PreviousDisplay { get; }
    public string TrendIcon { get; }
    public string TrendColor { get; }
}

public sealed class OutlierRow
{
    public OutlierRow(OutlierStore o, BenchmarkMetric metric)
    {
        Store = o;
        DisplayValue = MultiStoreBenchmarkUseCase.FormatValue(o.Value, metric);
        SigmaText = $"{o.DeviationSigma:F2}σ";
        DirectionAz = o.AboveAverage ? "Ortalamadan yüksəkdir" : "Ortalamadan aşağıdır";
        BadgeToken = (o.AboveAverage, metric.LowerIsBetter()) switch
        {
            (true, true) => "State.Danger",
            (false, true) => "State.Success",
            (true, false) => "State.Success",
            _ => "State.Warning",
        };
    }
    public OutlierStore Store { get; }
    public string DisplayValue { get; }
    public string SigmaText { get; }
    public string DirectionAz { get; }
    public string BadgeToken { get; }
}
