using System;
using System.Collections.Generic;
using System.Globalization;

namespace KompasOS.Core.Domain.Reports;

/// <summary>SPEC bölmə 6 — hesabat dövrü üçün yararsız periyod atılır.</summary>
public class ReportPeriodException : Exception
{
    public ReportPeriodException(string message) : base(message) { }
}

/// <summary>Aralıq Root həddindən uzundur — AYRI SİNİF: düzəliş fərqlidir (qısalt VƏ YA həddi artır).</summary>
public sealed class ReportRangeTooLongException : ReportPeriodException
{
    public ReportRangeTooLongException(int dayCount, int maximum)
        : base($"Seçilmiş aralıq {dayCount} gündür — icazə verilən maksimum {maximum} gündür. " +
               "Aralığı qısaldın və ya ROOT-dan «REPORT_RANGE_MAX_DAYS» parametrini artırın.")
    {
        DayCount = dayCount;
        Maximum = maximum;
    }
    public int DayCount { get; }
    public int Maximum { get; }
}

/// <summary>Aylıq açar (<c>YYYY-MM</c>) — <c>Fine.ExportedPeriod</c> ilə eynidir.</summary>
public sealed record ReportPeriod
{
    public const int EarliestReportYear = 2000;
    public const int MonthsInYear = 12;

    public ReportPeriod(int year, int month)
    {
        if (month < 1 || month > MonthsInYear)
            throw new ReportPeriodException($"Ay 1–{MonthsInYear} aralığında olmalıdır: {month}");
        if (year < EarliestReportYear)
            throw new ReportPeriodException($"İl yararsızdır: {year}");
        Year = year;
        Month = month;
    }

    public int Year { get; }
    public int Month { get; }

    /// <summary><c>Fine.ExportedPeriod</c> üçün açar.</summary>
    public string Key => $"{Year:D4}-{Month:D2}";

    public ReportRange ToRange() => ReportRange.ForMonth(Year, Month);

    public override string ToString() => Key;
}

/// <summary>
/// İxtiyari hesabat aralığı — <c>[Tam Ay]</c> onun xüsusi halıdır (Faza 7). Python
/// <c>reporting.py::ReportRange</c> köçürməsi.
/// <para><b><see cref="Key"/> iki formatlıdır:</b> tam ay üçün <c>"YYYY-MM"</c> (Faza 7-dən əvvəlki ilə
/// eyni açar — köhnə <c>exported_period</c> sətirləri ilə müqayisə edilə bilir); qeyri-tam üçün
/// <c>"YYYY-MM-DD_YYYY-MM-DD"</c>. Ayırıcı <c>_</c> seçildi, <c>..</c> yox: fayl adında Windows-un
/// uzantı kimi oxuma riski.</para>
/// </summary>
public sealed record ReportRange
{
    public ReportRange(DateOnly start, DateOnly end)
    {
        if (end < start)
            throw new ReportPeriodException(
                $"Aralığın bitmə tarixi başlanğıcdan əvvəl ola bilməz: {start:yyyy-MM-dd} > {end:yyyy-MM-dd}");
        if (start.Year < ReportPeriod.EarliestReportYear)
            throw new ReportPeriodException($"İl yararsızdır: {start.Year}");
        Start = start;
        End = end;
    }

    public DateOnly Start { get; }
    public DateOnly End { get; }

    public static ReportRange ForMonth(int year, int month)
    {
        var period = new ReportPeriod(year, month);   // validasiya həvalə
        var lastDay = DateTime.DaysInMonth(period.Year, period.Month);
        return new ReportRange(
            new DateOnly(period.Year, period.Month, 1),
            new DateOnly(period.Year, period.Month, lastDay));
    }

    /// <summary>HƏR İKİ uc DAXİLDİR — bir günlük aralıq 1 qaytarır.</summary>
    public int DayCount => (End.ToDateTime(TimeOnly.MinValue) - Start.ToDateTime(TimeOnly.MinValue)).Days + 1;

    public bool IsFullMonth
    {
        get
        {
            if (Start.Year != End.Year || Start.Month != End.Month) return false;
            var lastDay = DateTime.DaysInMonth(Start.Year, Start.Month);
            return Start.Day == 1 && End.Day == lastDay;
        }
    }

    public string Key => IsFullMonth
        ? $"{Start.Year:D4}-{Start.Month:D2}"
        : $"{Start:yyyy-MM-dd}_{End:yyyy-MM-dd}";

    public bool Contains(DateOnly day) => Start <= day && day <= End;

    public override string ToString() => Key;
}

/// <summary>FAYL 1 sətri — bölmə 6-da sadalanan sütunlarla eyni ardıcıllıqda.</summary>
public sealed record MonthlyAttendanceRow(
    Guid EmployeeId,
    string FullName,
    string StoreName,
    string PositionName,
    int NormWorkDays,
    int ActualWorkedDays,
    int OffDays,
    int UnauthorizedAbsences);

/// <summary>FAYL 2 sətri. <see cref="OpenAppealCount"/> = pəncərəsi açıq olduğu üçün xaric edilən cərimə sayı.</summary>
public sealed record BonusPenaltyRow(
    Guid EmployeeId,
    string FullName,
    string StoreName,
    decimal GrossSales,
    int EarnedPoints,
    int ConfirmedFineCount,
    decimal TotalFineAmount,
    int OpenAppealCount = 0,
    int AlreadyExportedCount = 0);
