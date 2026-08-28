using System;

namespace KompasOS.Core.Domain.Staffing;

/// <summary>
/// SPEC v2 Faza 6 — Python <c>staffing_pattern.py</c> köçürməsi. Bir mağazanın
/// bir həftə günü üçün hesablanmış tarixi-nümunə orta işçi sayı.
/// <para>
/// <b>Value object:</b> tam törəmə məlumatdır və <c>attendance_records</c>-dan
/// istənilən an yenidən hesablanır — audit yazmır, hadisə yaymır.
/// </para>
/// <para>
/// <b>Weekday semantikası:</b> ISO həftə günü (1 = Bazar ertəsi, 7 = Bazar) — SQL
/// tərəfi <c>EXTRACT(ISODOW)</c> ilə eyni; <see cref="DayOfWeek"/> enum-un
/// 0=Sunday konvensiyasından FƏRQLİDİR.
/// </para>
/// </summary>
public sealed class StaffingPatternSuggestion
{
    public StaffingPatternSuggestion(
        Guid tenantId, Guid storeId, int isoWeekday,
        decimal avgHistoricalHeadcount, decimal? campaignAdjustedHeadcount,
        int basedOnWeeks, DateTimeOffset calculatedAt)
    {
        if (isoWeekday is < 1 or > 7)
            throw new ArgumentOutOfRangeException(nameof(isoWeekday),
                "ISO həftə günü 1..7 aralığında olmalıdır (1 = Bazar ertəsi).");
        if (avgHistoricalHeadcount < 0)
            throw new ArgumentOutOfRangeException(nameof(avgHistoricalHeadcount),
                "Orta işçi sayı mənfi ola bilməz.");
        if (basedOnWeeks <= 0)
            throw new ArgumentOutOfRangeException(nameof(basedOnWeeks),
                "Pəncərə həftə sayı müsbət olmalıdır.");
        if (calculatedAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("Hesablama vaxtı UTC ofsetlə verilməlidir.", nameof(calculatedAt));

        TenantId = tenantId;
        StoreId = storeId;
        IsoWeekday = isoWeekday;
        AvgHistoricalHeadcount = avgHistoricalHeadcount;
        CampaignAdjustedHeadcount = campaignAdjustedHeadcount;
        BasedOnWeeks = basedOnWeeks;
        CalculatedAt = calculatedAt;
    }

    public Guid TenantId { get; }
    public Guid StoreId { get; }
    public int IsoWeekday { get; }
    public decimal AvgHistoricalHeadcount { get; }
    public decimal? CampaignAdjustedHeadcount { get; }
    public int BasedOnWeeks { get; }
    public DateTimeOffset CalculatedAt { get; }
}

/// <summary>
/// Bir gün üçün müşahidə olunmuş faktiki işçi sayı — <c>attendance_records</c>-dan gələn xam siqnal.
/// </summary>
public sealed record StoreDayHeadcount(DateOnly WorkDate, int Headcount);
