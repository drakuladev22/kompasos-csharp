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

    /// <summary>Excel altlığında və ekranda görünən Azərbaycanca ad («Avqust 2026»).
    /// Python <c>reporting.py::ReportPeriod.label_az</c> köçürməsi.</summary>
    public string LabelAz => $"{ReportMonthNames.Az[Month - 1]} {Year}";

    public ReportRange ToRange() => ReportRange.ForMonth(Year, Month);

    public override string ToString() => Key;
}

/// <summary>
/// Ay adları — <c>CultureInfo("az")</c> İSTİFADƏ OLUNMUR: hesabat mətni maşında
/// quraşdırılmış dildən ASILI OLMAMALIDIR (eyni fayl fərqli PC-də fərqli dildə
/// çıxsaydı, mühasib iki ayrı hesabat aldığını düşünərdi). Python
/// <c>reporting.py::_MONTHS_AZ</c> ilə hərf-hərf eynidir.
/// </summary>
public static class ReportMonthNames
{
    public static readonly string[] Az =
    {
        "Yanvar", "Fevral", "Mart", "Aprel", "May", "İyun",
        "İyul", "Avqust", "Sentyabr", "Oktyabr", "Noyabr", "Dekabr",
    };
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

    /// <summary>Excel altlığı üçün Azərbaycanca ad: tam ay → «Avqust 2026»,
    /// qeyri-tam → «01.08.2026 – 15.08.2026». Python
    /// <c>reporting.py::ReportRange.label_az</c> köçürməsi (ayırıcı EN TİRE «–»).</summary>
    public string LabelAz => IsFullMonth
        ? $"{ReportMonthNames.Az[Start.Month - 1]} {Start.Year}"
        : $"{Start:dd.MM.yyyy} – {End:dd.MM.yyyy}";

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

/// <summary>
/// FAYL 2 sətri. <see cref="OpenAppealCount"/> = pəncərəsi açıq olduğu üçün xaric edilən cərimə sayı.
/// <para>
/// <b>SAHİBKAR PAYI SÜTUNLARI (<see cref="OwnerSharePercent"/>, <see cref="OwnerShareAmount"/>,
/// <see cref="RemainderAmount"/>) SONA ƏLAVƏ EDİLİB, ORTAYA YOX:</b> Python yazıcısının
/// sənədləşdirdiyi qayda — mövcud sütunların SIRASI dəyişməməlidir, çünki mühasibin
/// <c>SUM(G:G)</c> düsturları, 1C idxal şablonları və pul formatının bağlı olduğu
/// hərflər (D, G) yerində qalmalıdır.
/// </para>
/// <para>
/// <b>ZƏMANƏT:</b> <c>OwnerShareAmount + RemainderAmount == TotalFineAmount</c> —
/// hər sətirdə, hər faizdə (bax <see cref="KompasOS.Core.Domain.Policies.FineSharePolicy"/>).
/// </para>
/// </summary>
/// <param name="TotalFineAmount">Cərimənin TAM məbləği — işçinin premiyasından tutulan.
/// Sahibkar payı bunu AZALTMIR, yalnız bölür.</param>
/// <param name="OwnerSharePercent">Hesabat qurulan andakı <c>FINE_OWNER_SHARE_PERCENT</c>.
/// Sətirdə saxlanılır ki, fayl arxivə düşəndən sonra faizin nə olduğu sənəddən görünsün —
/// Root parametri sonradan dəyişsə köhnə hesabat öz faizini daşımalıdır.</param>
public sealed record BonusPenaltyRow(
    Guid EmployeeId,
    string FullName,
    string StoreName,
    decimal GrossSales,
    int EarnedPoints,
    int ConfirmedFineCount,
    decimal TotalFineAmount,
    int OpenAppealCount = 0,
    int AlreadyExportedCount = 0,
    decimal OwnerSharePercent = 0m,
    decimal OwnerShareAmount = 0m,
    decimal RemainderAmount = 0m,
    int DisputedFineCount = 0)
{
    /// <summary>Python <c>BonusPenaltyRow.has_deferred_fines</c> — «Etiraz Pəncərəsi»
    /// sütununun «Bağlı» yoxsa «N cərimə gözləyir» yazacağını təyin edir.</summary>
    public bool HasDeferredFines => OpenAppealCount > 0;

    /// <summary>
    /// Etirazı QƏRARSIZ qalmış cərimə var — «Bağlı» yazmaq YALAN olardı.
    /// <para>
    /// <b>Niyə ayrı sahə:</b> <see cref="OpenAppealCount"/> «pəncərə hələ açıqdır» deməkdir
    /// (işçi etiraz edə bilər), bu isə «etiraz EDİLİB, qərar yoxdur». İkisini birləşdirsək
    /// mühasib hansı pulun gələcək ayda tutulacağını ayırd edə bilməzdi.
    /// </para>
    /// </summary>
    public bool HasDisputedFines => DisputedFineCount > 0;
}
