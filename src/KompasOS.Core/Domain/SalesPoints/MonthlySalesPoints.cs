using System;

namespace KompasOS.Core.Domain.SalesPoints;

/// <summary>
/// AYLIQ SATIŞ XALI — sahibin qaydası (2026-09-28): «1C üzərindən bağlantı qurduqdan sonra KPI
/// balları aylıq satışa uyğun bal sistemi ilə hesablanacaq … tutaq ki 1000 AZN satış 1 baldır».
///
/// <para>
/// <b>Xal = aşağı yuvarlaqlaşdırılmış (aylıq satış / dərəcə).</b> Dərəcə Root parametridir
/// (<c>SALES_POINTS_CURRENCY_PER_POINT</c>). Aşağı yuvarlaqlaşdırma qəsdəndir: 1 999 AZN «2 bal»
/// verməməlidir, qalıq isə növbəti hesablamada itmir — ay CƏMİ yenidən hesablanır.
/// </para>
///
/// <para>
/// <b>Təsdiq DELTA ilə aparılır:</b> ay ərzində gec gələn satış (1C sinxronu gecikə bilər) və ya
/// təkrar təsdiq heç vaxt eyni xalı iki dəfə vermir — verilən = hesablanan − artıq verilmiş. Mənfi
/// delta (qaytarma, düzəliş) avtomatik xal SİLMİR: xal işçinin pulu kimidir, azaldılması etiraz /
/// düzəliş yolu ilə, adı olan qərarla olur.
/// </para>
/// </summary>
public static class MonthlySalesPoints
{
    /// <summary>Ay cəmindən xal. Dərəcə 0 və ya mənfidirsə 0 (səhv konfiqurasiya xal yaratmamalıdır).</summary>
    public static int PointsFor(decimal monthlySales, decimal currencyPerPoint)
    {
        if (currencyPerPoint <= 0m || monthlySales <= 0m) return 0;
        var points = decimal.Floor(monthlySales / currencyPerPoint);
        return points > int.MaxValue ? int.MaxValue : (int)points;
    }

    /// <summary>Bu təsdiqdə veriləcək xal — artıq verilmiş xal çıxılır, mənfi olmur.</summary>
    public static int DeltaToAward(int computed, int alreadyAwarded) => Math.Max(0, computed - alreadyAwarded);

    private const string ReasonTag = "SALES_MONTH:";

    /// <summary>Ledger sətrinin səbəb başlığı — təkrar təsdiqdə «artıq verilmiş» məhz bununla tapılır.</summary>
    public static string ReasonPrefix(DateOnly monthStart)
        => ReasonTag + monthStart.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Ledger səbəbindən ayı oxuyur — işçinin «Xal detalı»nda «Aylıq satış — Sentyabr 2026»
    /// yazmaq üçün. Aylıq sətrin satış əməliyyatı yoxdur; bu olmasaydı ekran onu «Əl ilə
    /// verilib» adlandırardı, halbuki mənbə 1C satışıdır.
    /// </summary>
    public static bool TryParseMonth(string? reason, out DateOnly monthStart)
    {
        monthStart = default;
        if (reason is null || !reason.StartsWith(ReasonTag, StringComparison.Ordinal)) return false;
        var tail = reason.AsSpan(ReasonTag.Length);
        if (tail.Length < 7) return false;
        return DateOnly.TryParseExact(tail[..7], "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out monthStart);
    }

    /// <summary>«Sentyabr 2026» — maşının dilindən asılı olmayan ad (<see cref="Reports.ReportMonthNames"/>).</summary>
    public static string MonthLabel(DateOnly monthStart)
        => $"{Reports.ReportMonthNames.Az[monthStart.Month - 1]} {monthStart.Year}";

    /// <summary>Ayın ilk günü — istənilən tarixdən.</summary>
    public static DateOnly MonthStart(DateOnly day) => new(day.Year, day.Month, 1);
}

/// <summary>Aylıq satış xalı təsdiqləndi — işçiyə bildiriş («Sentyabr satışları üçün +12 xal»).</summary>
public sealed record MonthlySalesPointsAwardedEvent(
    Guid TenantId, Guid EmployeeId, DateOnly MonthStart, int Points, decimal MonthlySales,
    DateTimeOffset OccurredAt) : IDomainEvent;
