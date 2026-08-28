using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Benchmarks;

/// <summary>Native benchmark metrikləri (bax kompasos11.md — 1C xam satış BURADA YOXDUR).</summary>
public enum BenchmarkMetric
{
    FineCount = 0,
    AttendanceRate = 1,
    PointsBalance = 2,
    OvertimeHours = 3,
    TurnoverRisk = 4,
    AuditScore = 5,
}

public enum TrendDirection { Up, Down, Flat }
internal enum NetworkAggregation { Sum, Average }

public static class BenchmarkMetricExtensions
{
    /// <summary>«Ən yaxşı» nəyi göstərir — metrikin ÖZÜNÜN tərifi.
    /// Cərimə/overtime/turnover — AZ yaxşıdır; davamiyyət/xal/audit — ÇOX yaxşıdır.</summary>
    public static bool LowerIsBetter(this BenchmarkMetric m) => m switch
    {
        BenchmarkMetric.FineCount => true,
        BenchmarkMetric.OvertimeHours => true,
        BenchmarkMetric.TurnoverRisk => true,
        _ => false,
    };
    internal static NetworkAggregation Aggregation(this BenchmarkMetric m) => m switch
    {
        BenchmarkMetric.FineCount => NetworkAggregation.Sum,
        BenchmarkMetric.OvertimeHours => NetworkAggregation.Sum,
        BenchmarkMetric.PointsBalance => NetworkAggregation.Sum,
        _ => NetworkAggregation.Average,
    };
    public static string LabelAz(this BenchmarkMetric m) => m switch
    {
        BenchmarkMetric.FineCount => "Cərimə sayı",
        BenchmarkMetric.AttendanceRate => "Davamiyyət faizi",
        BenchmarkMetric.PointsBalance => "Xal balansı",
        BenchmarkMetric.OvertimeHours => "Overtime saatı",
        BenchmarkMetric.TurnoverRisk => "Turnover riski",
        BenchmarkMetric.AuditScore => "Audit balı",
        _ => m.ToString(),
    };
}

/// <summary>Reytinq Cədvəli — bir mağaza sətri.</summary>
public sealed record RankingRow(
    int Rank, Guid StoreId, string StoreName,
    double Value, string DisplayValue,
    double? PreviousValue, TrendDirection Trend);

/// <summary>Mağaza-qarşı-Şəbəkə görünüşü.</summary>
public sealed record StoreVsNetworkView(
    BenchmarkMetric Metric, Guid StoreId, string StoreName,
    double? StoreValue, double? NetworkAverage, int NetworkStoreCount);

public sealed record TrendPoint(string PeriodLabel, double? Value);

public sealed record OutlierStore(
    Guid StoreId, string StoreName, double Value,
    double DeviationSigma, bool AboveAverage);

public sealed record OutlierReport(
    BenchmarkMetric Metric, double? Mean, double? Stdev,
    double ThresholdSigma, IReadOnlyList<OutlierStore> Outliers);
