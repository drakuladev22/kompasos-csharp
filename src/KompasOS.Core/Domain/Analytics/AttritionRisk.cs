using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace KompasOS.Core.Domain.Analytics;

/// <summary>
/// SPEC Faza 9 #21 — İşdən çıxma riski hesablama qaydaları. Python <c>domain/attrition_rules.py</c>
/// köçürməsi.
/// <para>
/// <b>YALNIZ KompasOS-un ÖZ datası:</b> cərimə/davamiyyət/staj/icazə — 1C-yə TOXUNMUR (bax
/// modul başlığı; statik <c>ast</c> qapısı ilə qorunur Python-da).
/// </para>
/// </summary>
public enum AttritionSignal
{
    FineTrend = 0,
    UnauthorizedAbsence = 1,
    NewHire = 2,
    LeaveUsage = 3,
    /// <summary>Yekun bal 100-ə sıxılan hal — aşkar amil deyil, çağırış nöqtəsində gizlədilir.</summary>
    ScoreCap = 99,
}

/// <summary>Yeddi ROOT parametri, bir dəfə oxunmuş halda. Python <c>AttritionWeights</c> köçürməsi.</summary>
public sealed record AttritionWeights(
    int FineTrendWeight,
    int AttendanceViolationWeight,
    int NewHireRiskPoints,
    int NewHireThresholdMonths,
    int LeaveUsageWeight,
    int WindowMonths,
    int HighRiskThreshold);

/// <summary>Bir işçi üçün SQL aqreqasiyasından hazır gələn xam siqnallar.</summary>
public sealed record EmployeeAttritionSignals(
    Guid EmployeeId,
    Guid? StoreId,
    DateOnly? HireDate,
    int FineCountRecentHalf,
    int FineCountPriorHalf,
    int UnauthorizedAbsences,
    int LeaveMinutesUsed);

/// <summary>Bir amilin nəticəyə töhfəsi — həm bal, həm izah.</summary>
public sealed record AttritionFactor(
    AttritionSignal Signal,
    int Points,
    string ExplanationAz);

/// <summary>Hesablama nəticəsi — bal + amillər + hədd (dedupe üçün lazımdır).</summary>
public sealed class AttritionScoreResult
{
    private readonly List<AttritionFactor> _factors = new();

    public AttritionScoreResult(double score, int highRiskThreshold, IEnumerable<AttritionFactor> factors)
    {
        Score = Math.Round(score, 2);
        HighRiskThreshold = highRiskThreshold;
        _factors.AddRange(factors);
    }

    public double Score { get; }
    public int HighRiskThreshold { get; }
    public IReadOnlyList<AttritionFactor> Factors => _factors;
    public bool IsHighRisk => Score >= HighRiskThreshold;
}

/// <summary>Bir sətirlik saxlanmış bal (upsert olunur — bir işçi üçün bir sətir).</summary>
public sealed class AttritionRiskScore
{
    public AttritionRiskScore(
        Guid tenantId, Guid employeeId, double score,
        DateOnly scoreDate, DateTimeOffset calculatedAt,
        IReadOnlyList<AttritionFactor> factors)
    {
        if (calculatedAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("UTC ofsetlə verilməlidir.", nameof(calculatedAt));
        TenantId = tenantId;
        EmployeeId = employeeId;
        Score = Math.Round(score, 2);
        ScoreDate = scoreDate;
        CalculatedAt = calculatedAt;
        Factors = new ReadOnlyCollection<AttritionFactor>(new List<AttritionFactor>(factors));
    }

    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public double Score { get; }
    public DateOnly ScoreDate { get; }
    public DateTimeOffset CalculatedAt { get; }
    public IReadOnlyList<AttritionFactor> Factors { get; }
}

/// <summary>Saf hesablama — I/O yoxdur, test və determinstiklik üçün.</summary>
public static class AttritionRiskCalculator
{
    public static AttritionScoreResult Calculate(EmployeeAttritionSignals signals,
        AttritionWeights weights, int monthlyLeaveMinutesLimit, DateOnly asOf)
    {
        var factors = new List<AttritionFactor>();
        double score = 0;

        // 1) Cərimə tendensiyası — son yarımın əvvəlkindən artımı.
        var trend = signals.FineCountRecentHalf - signals.FineCountPriorHalf;
        if (trend > 0 && weights.FineTrendWeight > 0)
        {
            var pts = trend * weights.FineTrendWeight;
            factors.Add(new AttritionFactor(AttritionSignal.FineTrend, pts,
                $"Son yarımda cərimə sayı {trend} qədər artıb (əvvəlki: {signals.FineCountPriorHalf}, cari: {signals.FineCountRecentHalf})."));
            score += pts;
        }

        // 2) İcazəsiz qayıb.
        if (signals.UnauthorizedAbsences > 0 && weights.AttendanceViolationWeight > 0)
        {
            var pts = signals.UnauthorizedAbsences * weights.AttendanceViolationWeight;
            factors.Add(new AttritionFactor(AttritionSignal.UnauthorizedAbsence, pts,
                $"{signals.UnauthorizedAbsences} icazəsiz qayıb."));
            score += pts;
        }

        // 3) Yeni işçi bonusu — staj hədddən azdırsa risk artır.
        if (signals.HireDate.HasValue && weights.NewHireRiskPoints > 0 && weights.NewHireThresholdMonths > 0)
        {
            var tenure = TenureMonths(signals.HireDate.Value, asOf);
            if (tenure < weights.NewHireThresholdMonths)
            {
                factors.Add(new AttritionFactor(AttritionSignal.NewHire, weights.NewHireRiskPoints,
                    $"Staj {tenure} ay ({weights.NewHireThresholdMonths} aydan az) — yeni işçi riski."));
                score += weights.NewHireRiskPoints;
            }
        }

        // 4) İcazə istifadə payı — cari ayda limitin nə qədəri istifadə olunub.
        if (monthlyLeaveMinutesLimit > 0 && weights.LeaveUsageWeight > 0)
        {
            var ratio = (double)signals.LeaveMinutesUsed / monthlyLeaveMinutesLimit;
            var pts = (int)Math.Round(ratio * weights.LeaveUsageWeight);
            if (pts > 0)
            {
                factors.Add(new AttritionFactor(AttritionSignal.LeaveUsage, pts,
                    $"İcazə istifadəsi limitin {Math.Round(ratio * 100)}%-i qədərdir."));
                score += pts;
            }
        }

        // Bal 100-ə sıxılır (SPEC — normal miqyas).
        if (score > 100)
        {
            var overflow = score - 100;
            score = 100;
            factors.Add(new AttritionFactor(AttritionSignal.ScoreCap, -(int)Math.Round(overflow),
                "Bal 100-ə sıxıldı."));
        }

        return new AttritionScoreResult(score, weights.HighRiskThreshold, factors);
    }

    public static int TenureMonths(DateOnly hireDate, DateOnly asOf)
    {
        if (asOf <= hireDate) return 0;
        var months = (asOf.Year - hireDate.Year) * 12 + (asOf.Month - hireDate.Month);
        if (asOf.Day < hireDate.Day) months -= 1;
        return Math.Max(0, months);
    }
}
