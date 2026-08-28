using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Compliance;

/// <summary>
/// SPEC Faza 6 #14 — Əmək qanunu XƏBƏRDARLIQ növü. BLOKLAYICI DEYİL.
/// Python <c>domain/labor_rules.py::LaborRuleKind</c> köçürməsi.
/// </summary>
public enum LaborRuleKind
{
    MinRest = 0,
    MandatoryBreak = 1,
    MaxConsecutiveDays = 2,
}

/// <summary>
/// Dörd ROOT parametri, bir dəfə oxunmuş halda. Python <c>LaborLimits</c> köçürməsi.
/// <para><b>SIFIR = QAYDA SUSUR:</b> qəsdli seçim — Root bir qaydanı söndürmək istəsə həddi 0
/// qoyur. Mənfi dəyər 0-a yuvarlaqlaşdırılır (ekranı yan keçən skripti tutur).</para>
/// </summary>
public sealed record LaborLimits(
    int MinRestHours,
    int MandatoryBreakMinutes,
    int BreakRequiredAfterHours,
    int MaxConsecutiveWorkDays)
{
    public static LaborLimits Sanitize(int minRestHours, int mandatoryBreakMinutes,
        int breakRequiredAfterHours, int maxConsecutiveWorkDays)
        => new(Math.Max(0, minRestHours), Math.Max(0, mandatoryBreakMinutes),
               Math.Max(0, breakRequiredAfterHours), Math.Max(0, maxConsecutiveWorkDays));
}

/// <summary>
/// Sabit saat aralığı (məs. 09:00-18:00). Gecə növbələri üçün <see cref="EndsOn"/> tarixi
/// növbəti günə sürüşdürür (bax modul başlığı — gecə növbəsi).
/// </summary>
public sealed record ShiftSchedule(TimeOnly Start, TimeOnly End)
{
    public bool IsOvernight => End <= Start;
    public TimeSpan Duration => IsOvernight
        ? (End.ToTimeSpan() + TimeSpan.FromHours(24) - Start.ToTimeSpan())
        : (End.ToTimeSpan() - Start.ToTimeSpan());
    public DateTimeOffset StartsOn(DateOnly day) => new(day, Start, TimeSpan.Zero);
    public DateTimeOffset EndsOn(DateOnly day)
    {
        var endDay = IsOvernight ? day.AddDays(1) : day;
        return new DateTimeOffset(endDay, End, TimeSpan.Zero);
    }
}

/// <summary>Bir işçinin bir günü — qayda mühərriki üçün minimal görünüş.</summary>
public sealed record PlannedShift(DateOnly ShiftDate, bool IsOffDay, ShiftSchedule? Schedule)
{
    public bool IsWorkingDay => !IsOffDay;
}

/// <summary>
/// Bir pozuntu — BLOKLAYICI DEYİL, xəbərdarlıqdır. <see cref="MessageAz"/> hazır cümlədir
/// (hədd dəyəri mesajın içindədir, iki yerdə formatlanma qarşısını alır).
/// </summary>
public sealed record LaborRuleFinding(
    LaborRuleKind Kind,
    DateOnly ShiftDate,
    string MessageAz,
    DateOnly? RelatedDate = null);

/// <summary>
/// SAF DOMEN QAYDALARI — I/O YOXDUR. `evaluate_labor_rules` köçürməsi. Üç qayda:
/// minimum istirahət, məcburi fasilə, maksimum ardıcıl iş günü.
/// </summary>
public static class LaborRuleEvaluator
{
    public static IReadOnlyList<LaborRuleFinding> Evaluate(
        PlannedShift target, IEnumerable<PlannedShift> window, LaborLimits limits)
    {
        var plan = new Dictionary<DateOnly, PlannedShift>();
        foreach (var s in window) plan[s.ShiftDate] = s;
        plan[target.ShiftDate] = target;

        var findings = new List<LaborRuleFinding>();
        findings.AddRange(CheckMinRest(target, plan, limits));
        findings.AddRange(CheckMandatoryBreak(target, limits));
        findings.AddRange(CheckConsecutiveDays(target, plan, limits));
        return findings;
    }

    private static IEnumerable<LaborRuleFinding> CheckMinRest(
        PlannedShift target, Dictionary<DateOnly, PlannedShift> plan, LaborLimits limits)
    {
        if (limits.MinRestHours <= 0 || target.IsOffDay || target.Schedule is null) yield break;
        var required = TimeSpan.FromHours(limits.MinRestHours);

        var previous = NearestWorkingDay(plan, target.ShiftDate, step: -1);
        if (previous is not null && previous.Schedule is not null)
        {
            var rest = target.Schedule.StartsOn(target.ShiftDate) - previous.Schedule.EndsOn(previous.ShiftDate);
            if (rest < required)
                yield return RestFinding(target.ShiftDate, previous.ShiftDate, rest, limits, earlierIsPrevious: true);
        }
        var following = NearestWorkingDay(plan, target.ShiftDate, step: 1);
        if (following is not null && following.Schedule is not null)
        {
            var rest = following.Schedule.StartsOn(following.ShiftDate) - target.Schedule.EndsOn(target.ShiftDate);
            if (rest < required)
                yield return RestFinding(target.ShiftDate, following.ShiftDate, rest, limits, earlierIsPrevious: false);
        }
    }

    private static LaborRuleFinding RestFinding(DateOnly shiftDate, DateOnly relatedDate,
        TimeSpan rest, LaborLimits limits, bool earlierIsPrevious)
    {
        var neighbour = earlierIsPrevious ? "əvvəlki" : "sonrakı";
        string detail = rest < TimeSpan.Zero
            ? $"{neighbour} növbə ({relatedDate:yyyy-MM-dd}) ilə ÜST-ÜSTƏ DÜŞÜR — aralarında istirahət qalmır"
            : $"{neighbour} növbə ({relatedDate:yyyy-MM-dd}) ilə arasında yalnız {FormatDuration(rest)} qalır";
        return new LaborRuleFinding(
            LaborRuleKind.MinRest, shiftDate,
            $"Əmək qanunu xəbərdarlığı: {detail}. Tələb olunan minimum istirahət {limits.MinRestHours} saatdır. " +
            "Təyinat bloklanmadı — qərar sizindir.",
            RelatedDate: relatedDate);
    }

    private static PlannedShift? NearestWorkingDay(
        Dictionary<DateOnly, PlannedShift> plan, DateOnly origin, int step)
    {
        var cursor = origin.AddDays(step);
        while (plan.TryGetValue(cursor, out var shift))
        {
            if (shift.IsWorkingDay) return shift;
            cursor = cursor.AddDays(step);
        }
        return null;
    }

    private static IEnumerable<LaborRuleFinding> CheckMandatoryBreak(PlannedShift target, LaborLimits limits)
    {
        if (limits.MandatoryBreakMinutes <= 0 || limits.BreakRequiredAfterHours <= 0
            || target.IsOffDay || target.Schedule is null) yield break;
        var duration = target.Schedule.Duration;
        var threshold = TimeSpan.FromHours(limits.BreakRequiredAfterHours);
        if (duration <= threshold) yield break;
        yield return new LaborRuleFinding(
            LaborRuleKind.MandatoryBreak, target.ShiftDate,
            $"Əmək qanunu xəbərdarlığı: növbə {FormatDuration(duration)} davam edir. " +
            $"{limits.BreakRequiredAfterHours} saatdan uzun növbədə {limits.MandatoryBreakMinutes} dəqiqəlik " +
            "məcburi fasilə nəzərdə tutulmalıdır. Təyinat bloklanmadı — qərar sizindir.");
    }

    private static IEnumerable<LaborRuleFinding> CheckConsecutiveDays(
        PlannedShift target, Dictionary<DateOnly, PlannedShift> plan, LaborLimits limits)
    {
        if (limits.MaxConsecutiveWorkDays <= 0 || target.IsOffDay) yield break;

        var first = target.ShiftDate;
        while (true)
        {
            var previous = first.AddDays(-1);
            if (!plan.TryGetValue(previous, out var s) || !s.IsWorkingDay) break;
            first = previous;
        }
        var last = target.ShiftDate;
        while (true)
        {
            var following = last.AddDays(1);
            if (!plan.TryGetValue(following, out var s) || !s.IsWorkingDay) break;
            last = following;
        }
        var streak = (last.ToDateTime(TimeOnly.MinValue) - first.ToDateTime(TimeOnly.MinValue)).Days + 1;
        if (streak <= limits.MaxConsecutiveWorkDays) yield break;
        yield return new LaborRuleFinding(
            LaborRuleKind.MaxConsecutiveDays, target.ShiftDate,
            $"Əmək qanunu xəbərdarlığı: bu təyinatla işçinin ardıcıl iş günü sayı {streak} olur " +
            $"({first:yyyy-MM-dd} – {last:yyyy-MM-dd}). İcazə verilən maksimum {limits.MaxConsecutiveWorkDays} gündür. " +
            "Təyinat bloklanmadı — qərar sizindir.");
    }

    private static string FormatDuration(TimeSpan value)
    {
        var totalMinutes = (int)Math.Abs(value.TotalMinutes);
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return minutes == 0 ? $"{hours} saat" : $"{hours} saat {minutes} dəqiqə";
    }
}
