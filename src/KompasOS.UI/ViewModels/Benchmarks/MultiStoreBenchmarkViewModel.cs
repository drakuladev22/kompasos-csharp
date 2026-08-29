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
    public IReadOnlyList<BenchmarkMetric> MetricChoices { get; } = new[]
    {
        BenchmarkMetric.FineCount, BenchmarkMetric.AttendanceRate, BenchmarkMetric.PointsBalance,
        BenchmarkMetric.OvertimeHours, BenchmarkMetric.TurnoverRisk, BenchmarkMetric.AuditScore
    };

    [ObservableProperty] private BenchmarkMetric _metric = BenchmarkMetric.FineCount;
    [ObservableProperty] private ISeries[] _rankingSeries = Array.Empty<ISeries>();
    [ObservableProperty] private ISeries[] _trendSeries = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] _rankingXAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] _rankingYAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] _trendXAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] _trendYAxes = Array.Empty<Axis>();
    [ObservableProperty] private string _headline = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;

    public Guid ScopeTenantId { get; set; } = Guid.Empty;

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
        try
        {
            IsBusy = true;
            StatusMessage = "Metrik yüklənir…";
            var ranking = await _useCase.RankingAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, Metric);
            var outliers = await _useCase.OutliersAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, Metric);
            var trend = await _useCase.TrendAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, Metric);

            Rankings.Clear();
            foreach (var r in ranking) Rankings.Add(new RankingRowVm(r, Metric));

            Outliers.Clear();
            foreach (var o in outliers.Outliers) Outliers.Add(new OutlierRow(o, Metric));

            var labels = ranking.Select(r => r.StoreName).ToArray();
            var values = ranking.Select(r => r.Value).ToArray();
            RankingSeries = new ISeries[]
            {
                new ColumnSeries<double>
                {
                    Values = values,
                    Fill = new SolidColorPaint(SKColor.Parse("#F5A623")),
                    Name = Metric.LabelAz()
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
                ? $"Ortalama {MultiStoreBenchmarkUseCase.FormatValue(m, Metric)} • σ {outliers.Stdev:F2} • {Outliers.Count} outlier"
                : "Statistika üçün ən az iki mağaza lazımdır.";
            StatusMessage = $"{Rankings.Count} mağaza, metrik: {Metric.LabelAz()}.";
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Benchmark yüklənmədi");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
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
