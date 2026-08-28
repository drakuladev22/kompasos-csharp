using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Analytics;

/// <summary>
/// SPEC v2 Faza 7 — İki-nəfərlik davranış korrelyasiyası (fırıldaqçılıq şübhəsi).
/// Python <c>pair_correlation.py</c> köçürməsi.
/// <para>
/// <b>METRİKA:</b> Pearson korrelyasiyası YOX — «sinxronluq faizi». Formula:
/// <c>sinxronluk = |sinxron_günlər| / |eyni_mağazada_ortaq_iş_günlər|</c>.
/// HR üçün oxunaqlıdır və «hər ikisi eyni növbədə + biri örtsə» siqnallarını tutur.
/// </para>
/// <para>
/// <b>Ortaq gün = HƏR İKİSİNİN eyni mağazada işlədiyi gün.</b> Fərqli mağazaların üst-üstə
/// düşməsi təsadüfüdür (bir işçi kömək üçün başqa filiala gedibsə) — «eyni növbə» demək deyil.
/// </para>
/// </summary>
public sealed record PairCorrelationFinding(
    Guid LeftEmployeeId,
    Guid RightEmployeeId,
    Guid StoreId,
    int SharedDays,
    int SyncDays,
    double SyncSharePercent,
    double MedianGapMinutes,
    int ThresholdPercent);

/// <summary>Bir işçi üçün gün-gün giriş məlumatı (yerli gün + dəqiqə + mağaza).</summary>
public sealed record EmployeeDailyCheckIn(
    Guid EmployeeId,
    DateOnly LocalDay,
    Guid StoreId,
    double LocalMinutesSinceMidnight);

public static class PairCorrelationAnalyzer
{
    public const int MinPairableEmployees = 2;

    /// <summary>
    /// Sinxronluq faizini hesablayır və hədddən yüksək cütləri qaytarır. Boş girişdə boş nəticə.
    /// </summary>
    public static IReadOnlyList<PairCorrelationFinding> FindPairs(
        IEnumerable<EmployeeDailyCheckIn> checkIns,
        int minSharedDays, int syncMinutes, int thresholdPercent)
    {
        // employee → day → (store, minutes)
        var byEmployee = new Dictionary<Guid, Dictionary<DateOnly, (Guid Store, double Minutes)>>();
        foreach (var c in checkIns)
        {
            if (!byEmployee.TryGetValue(c.EmployeeId, out var days))
                byEmployee[c.EmployeeId] = days = new Dictionary<DateOnly, (Guid, double)>();
            days[c.LocalDay] = (c.StoreId, c.LocalMinutesSinceMidnight);   // gündə son giriş
        }
        if (byEmployee.Count < MinPairableEmployees)
            return Array.Empty<PairCorrelationFinding>();

        var ordered = byEmployee.Keys.OrderBy(g => g).ToList();
        var findings = new List<PairCorrelationFinding>();

        for (int i = 0; i < ordered.Count; i++)
        {
            for (int j = i + 1; j < ordered.Count; j++)
            {
                var left = byEmployee[ordered[i]];
                var right = byEmployee[ordered[j]];
                var stats = PairMatch(left, right, syncMinutes);
                if (stats is null || stats.SharedDays < minSharedDays) continue;
                var synchrony = 100d * stats.SyncDays / stats.SharedDays;
                if (synchrony < thresholdPercent) continue;
                findings.Add(new PairCorrelationFinding(
                    ordered[i], ordered[j], stats.StoreId,
                    stats.SharedDays, stats.SyncDays,
                    Math.Round(synchrony, 1),
                    Math.Round(Median(stats.Gaps), 1),
                    thresholdPercent));
            }
        }
        return findings;
    }

    private sealed record PairStats(Guid StoreId, int SharedDays, int SyncDays, IReadOnlyList<double> Gaps);

    private static PairStats? PairMatch(
        Dictionary<DateOnly, (Guid Store, double Minutes)> left,
        Dictionary<DateOnly, (Guid Store, double Minutes)> right,
        int syncMinutes)
    {
        var storeDays = new Dictionary<Guid, List<double>>();
        foreach (var (day, l) in left)
        {
            if (!right.TryGetValue(day, out var r)) continue;
            if (r.Store != l.Store) continue;   // «eyni mağaza» şərti
            if (!storeDays.TryGetValue(l.Store, out var list))
                storeDays[l.Store] = list = new List<double>();
            list.Add(Math.Abs(l.Minutes - r.Minutes));
        }
        if (storeDays.Count == 0) return null;

        // Ən çox ortaq günün olduğu mağaza cütün «ana» mağazasıdır.
        var winner = storeDays.OrderByDescending(kv => kv.Value.Count).First();
        var gaps = winner.Value;
        return new PairStats(
            winner.Key, gaps.Count,
            gaps.Count(g => g <= syncMinutes),
            gaps);
    }

    private static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
    }
}
