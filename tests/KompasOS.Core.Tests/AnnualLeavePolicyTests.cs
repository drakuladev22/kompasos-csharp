using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.AnnualLeave;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-28 — illik məzuniyyət siyasəti.
///
/// <para>
/// <b>Nə sınmışdı:</b> on <c>ANNUAL_LEAVE_*</c> Root parametrindən yalnız BİRİ oxunurdu.
/// Baza haqq, staj əlavəsi, köçürmə tavanı, «istifadə et ya itir» son tarixi, accrual
/// ritmi və dərəcəsi heç bir kod tərəfindən oxunmurdu — nəticədə
/// <c>AnnualLeaveUseCase.ApproveAsync</c>-in <c>deductedDays</c> parametri çağırandan
/// gələn SƏRBƏST rəqəm idi: sistem işçinin nə qədər haqqı olduğunu HESABLAMIRDI.
/// Bu, birbaşa pul/balans məsələsidir.
/// </para>
/// </summary>
public class AnnualLeavePolicyTests
{
    private static readonly DateOnly Hire2020 = new(2020, 1, 15);

    // ─────────────── haqq ───────────────

    [Fact]
    public void New_employee_gets_only_the_base_entitlement()
    {
        var days = AnnualLeavePolicy.EntitlementFor(
            baseDays: 21m, hireDate: new DateOnly(2026, 1, 1), asOf: new DateOnly(2026, 12, 31),
            seniorityPeriodYears: 5, seniorityBonusDays: 1m, seniorityBonusMaxDays: 5m);

        Assert.Equal(21m, days);
    }

    /// <summary>
    /// Staj əlavəsi TAMAMLANMIŞ dövrlərə görədir — 4 il 11 ay işləmiş işçi hələ 5 illik
    /// dövrü bitirməyib. «Az qalıb» yuvarlaqlaşdırması iki işçi arasında izahsız bir
    /// günlük fərq yaradardı.
    /// </summary>
    [Fact]
    public void Seniority_bonus_requires_a_completed_period()
    {
        var justBefore = AnnualLeavePolicy.EntitlementFor(
            21m, Hire2020, new DateOnly(2025, 1, 14), 5, 1m, 5m);
        var onAnniversary = AnnualLeavePolicy.EntitlementFor(
            21m, Hire2020, new DateOnly(2025, 1, 15), 5, 1m, 5m);

        Assert.Equal(21m, justBefore);
        Assert.Equal(22m, onAnniversary);
    }

    [Fact]
    public void Seniority_bonus_is_capped()
    {
        // 40 il staj → 8 dövr × 1 gün = 8, tavan 5.
        var days = AnnualLeavePolicy.EntitlementFor(
            21m, new DateOnly(1986, 1, 1), new DateOnly(2026, 6, 1), 5, 1m, 5m);

        Assert.Equal(26m, days);
    }

    /// <summary>Staj dövrü təyin edilməyibsə (0) əlavə HESABLANMIR — sıfıra bölmə də yoxdur.</summary>
    [Fact]
    public void Zero_seniority_period_disables_the_bonus()
    {
        var days = AnnualLeavePolicy.EntitlementFor(
            21m, Hire2020, new DateOnly(2026, 1, 1), 0, 1m, 5m);

        Assert.Equal(21m, days);
    }

    /// <summary>Tavan 0 = tavan YOXDUR (parametr təyin edilməyib), əlavənin qadağası deyil.</summary>
    [Fact]
    public void Zero_cap_means_no_cap()
    {
        var days = AnnualLeavePolicy.EntitlementFor(
            21m, new DateOnly(1986, 1, 1), new DateOnly(2026, 6, 1), 5, 1m, 0m);

        Assert.Equal(29m, days);   // 8 tamamlanmış dövr
    }

    [Fact]
    public void Hire_date_in_the_future_yields_no_seniority()
        => Assert.Equal(21m, AnnualLeavePolicy.EntitlementFor(
            21m, new DateOnly(2030, 1, 1), new DateOnly(2026, 1, 1), 5, 1m, 5m));

    // ─────────────── accrual ───────────────

    [Theory]
    [InlineData(AccrualPeriod.Annual, 1)]
    [InlineData(AccrualPeriod.Quarterly, 4)]
    [InlineData(AccrualPeriod.Monthly, 12)]
    public void Periods_per_year_matches_the_rhythm(AccrualPeriod period, int expected)
        => Assert.Equal(expected, AnnualLeavePolicy.PeriodsPerYear(period));

    /// <summary>
    /// Dərəcə 0 SENTİNELdir: «illik haqq ÷ dövr sayı». Root baza haqqı dəyişəndə dərəcə də
    /// ÖZÜ dəyişməlidir — iki ayrı yerdə saxlanılsaydı biri yenilənməyəndə səssiz
    /// uyğunsuzluq yaranardı.
    /// </summary>
    [Fact]
    public void Zero_rate_is_derived_from_the_entitlement()
    {
        Assert.Equal(1.75m, AnnualLeavePolicy.RateFor(21m, AccrualPeriod.Monthly, 0m));
        Assert.Equal(6m, AnnualLeavePolicy.RateFor(24m, AccrualPeriod.Quarterly, 0m));
    }

    [Fact]
    public void Explicit_rate_overrides_the_derived_one()
        => Assert.Equal(2m, AnnualLeavePolicy.RateFor(21m, AccrualPeriod.Monthly, 2m));

    /// <summary>İllik ritmdə haqq ilin BİRİNCİ günündən tamdır — dövr elə ilin özüdür.</summary>
    [Fact]
    public void Annual_rhythm_grants_everything_on_day_one()
        => Assert.Equal(21m, AnnualLeavePolicy.AccruedByDate(
            21m, AccrualPeriod.Annual, 0m, 2026, new DateOnly(2026, 1, 1)));

    /// <summary>
    /// TAMAMLANMIŞ dövrlərə görə — mart ayının ortasında işçi martın haqqını hələ
    /// qazanmayıb, lakin martın özü ÜÇÜNCÜ aydır və üç aylıq dövr tamamlanıb.
    /// </summary>
    [Theory]
    [InlineData(1, 1.75)]
    [InlineData(6, 10.5)]
    [InlineData(12, 21)]
    public void Monthly_accrual_grows_with_the_month(int month, double expected)
        => Assert.Equal((decimal)expected, AnnualLeavePolicy.AccruedByDate(
            21m, AccrualPeriod.Monthly, 0m, 2026, new DateOnly(2026, month, 15)));

    [Theory]
    [InlineData(2, 5.25)]     // I rüb
    [InlineData(5, 10.5)]     // II rüb
    [InlineData(11, 21)]      // IV rüb
    public void Quarterly_accrual_grows_with_the_quarter(int month, double expected)
        => Assert.Equal((decimal)expected, AnnualLeavePolicy.AccruedByDate(
            21m, AccrualPeriod.Quarterly, 0m, 2026, new DateOnly(2026, month, 1)));

    /// <summary>
    /// Qazanılan HAQQI ƏSLA aşmır — yuvarlaqlaşdırma və ya səhv dərəcə «22 gün qazandın,
    /// 21 haqqın var» kimi izahsız hal yaratmamalıdır.
    /// </summary>
    [Fact]
    public void Accrual_never_exceeds_the_entitlement()
    {
        var accrued = AnnualLeavePolicy.AccruedByDate(
            21m, AccrualPeriod.Monthly, ratePerPeriod: 5m, 2026, new DateOnly(2026, 12, 31));

        Assert.Equal(21m, accrued);
    }

    [Fact]
    public void Dates_outside_the_year_are_clamped()
    {
        Assert.Equal(0m, AnnualLeavePolicy.AccruedByDate(21m, AccrualPeriod.Monthly, 0m, 2026, new DateOnly(2025, 12, 31)));
        Assert.Equal(21m, AnnualLeavePolicy.AccruedByDate(21m, AccrualPeriod.Monthly, 0m, 2026, new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void Unknown_accrual_period_text_is_rejected_loudly()
    {
        Assert.Equal(AccrualPeriod.Annual, AnnualLeavePolicy.ParsePeriod("ANNUAL"));
        Assert.Equal(AccrualPeriod.Monthly, AnnualLeavePolicy.ParsePeriod(" monthly "));
        Assert.Throws<NotSupportedException>(() => AnnualLeavePolicy.ParsePeriod("WEEKLY"));
    }

    // ─────────────── köçürmə ───────────────

    [Theory]
    [InlineData(3, 5, 3)]      // tavandan az — hamısı köçür
    [InlineData(8, 5, 5)]      // tavanı aşan hissə İTİR
    [InlineData(0, 5, 0)]
    [InlineData(-2, 5, 0)]     // MƏNFİ balans yaranmır
    [InlineData(8, 0, 0)]      // tavan 0 = köçürmə yoxdur
    public void Carry_over_respects_the_cap_and_never_goes_negative(
        double unused, double cap, double expected)
        => Assert.Equal((decimal)expected,
            AnnualLeavePolicy.CarryOver((decimal)unused, (decimal)cap));

    /// <summary>
    /// Ayın uzunluğundan artıq gün nömrəsi həmin ayın SON gününə sıxılır — konfiqurasiya
    /// səhvi tarixi növbəti aya SÜRÜŞDÜRMƏMƏLİDİR.
    /// </summary>
    [Fact]
    public void Deadline_day_is_clamped_to_the_month_length()
    {
        Assert.Equal(new DateOnly(2026, 2, 28), AnnualLeavePolicy.CarryoverDeadline(2026, 2, 31));
        Assert.Equal(new DateOnly(2024, 2, 29), AnnualLeavePolicy.CarryoverDeadline(2024, 2, 31));  // uzun il
        Assert.Equal(new DateOnly(2026, 3, 31), AnnualLeavePolicy.CarryoverDeadline(2026, 3, 31));
    }

    [Fact]
    public void Deadline_month_out_of_range_is_clamped()
    {
        Assert.Equal(3, AnnualLeavePolicy.CarryoverDeadline(2026, 3, 1).Month);
        Assert.Equal(12, AnnualLeavePolicy.CarryoverDeadline(2026, 99, 1).Month);
        Assert.Equal(1, AnnualLeavePolicy.CarryoverDeadline(2026, 0, 1).Month);
    }

    /// <summary>Son tarixin ÖZÜ daxildir: «31 martadək» ifadəsi 31 martı əhatə edir.</summary>
    [Fact]
    public void Deadline_day_itself_is_still_usable()
    {
        var deadline = new DateOnly(2026, 3, 31);

        Assert.True(AnnualLeavePolicy.CarryoverStillUsable(new DateOnly(2026, 3, 31), deadline));
        Assert.False(AnnualLeavePolicy.CarryoverStillUsable(new DateOnly(2026, 4, 1), deadline));
    }

    // ─────────────── rəsmi bayramlar ───────────────

    /// <summary>
    /// Rəsmi bayram günü İŞ GÜNÜ sayılmır — əvvəl sayılırdı və işçinin balansından
    /// silinirdi, yəni qayda onun ƏLEYHİNƏ səhv edirdi.
    /// </summary>
    [Fact]
    public void Public_holidays_are_not_counted_as_working_days()
    {
        // 1–10 iyul 2026: matrisdə 4–5 iyul istirahətdirsə 8 iş günü. 2 iyul bayram olsa → 7.
        var start = new DateOnly(2026, 7, 1);
        var end = new DateOnly(2026, 7, 10);
        var holidays = new HashSet<DateOnly> { new(2026, 7, 2) };
        var offDays = Weekend;

        Assert.Equal(8m, AnnualLeavePolicy.CountLeaveDays(start, end, LeaveDayCountMode.WorkingDays, null, offDays));
        Assert.Equal(7m, AnnualLeavePolicy.CountLeaveDays(start, end, LeaveDayCountMode.WorkingDays, holidays, offDays));
    }

    /// <summary>
    /// TAPINTI #6 — istirahət günü <b>Shift Matrix-dən</b> gəlir, şənbə/bazardan yox.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>CountLeaveDays</c> şənbə/bazarı SABİT KODLA istirahət
    /// sayırdı, halbuki SPEC <c>WORKING_DAYS</c>-i «Shift Matrix-də istirahət günü olmayan
    /// günlər» kimi təyin edir. Pərakəndədə həftəsonu ən yüklü iş günüdür: həftəsonu
    /// işləyən satıcı hər məzuniyyətdə 2 gün «hədiyyə» alırdı, çərşənbə istirahət edən isə
    /// öz istirahət gününü də məzuniyyət balansından ödəyirdi.
    /// </para>
    /// </summary>
    [Fact]
    public void Off_days_come_from_the_shift_matrix_not_from_the_weekend()
    {
        // 1–10 iyul 2026. Satıcı həftəsonu İŞLƏYİR, istirahəti çərşənbədir (1 və 8 iyul).
        var start = new DateOnly(2026, 7, 1);
        var end = new DateOnly(2026, 7, 10);
        var offDays = new HashSet<DateOnly> { new(2026, 7, 1), new(2026, 7, 8) };

        Assert.Equal(8m, AnnualLeavePolicy.CountLeaveDays(start, end, LeaveDayCountMode.WorkingDays, null, offDays));

        // Həftəsonu (4–5 iyul) İŞ GÜNÜ kimi sayılır — köhnə kod onları çıxarırdı.
        Assert.DoesNotContain(new DateOnly(2026, 7, 4), offDays);
    }

    /// <summary>İstirahət günü olmayan işçidə (matris boş dəst) bütün günlər sayılır.</summary>
    [Fact]
    public void An_employee_with_no_off_days_is_charged_for_every_day()
        => Assert.Equal(10m, AnnualLeavePolicy.CountLeaveDays(
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 10),
            LeaveDayCountMode.WorkingDays, null, new HashSet<DateOnly>()));

    /// <summary>4–5 və 11 iyul 2026 — həftəsonu; köhnə testlərin bağlı olduğu dəst.</summary>
    private static readonly IReadOnlySet<DateOnly> Weekend = new HashSet<DateOnly>
    {
        new(2026, 7, 4), new(2026, 7, 5), new(2026, 7, 11),
    };

    /// <summary>Həftəsonuna düşən bayram İKİ dəfə çıxılmır.</summary>
    [Fact]
    public void A_holiday_falling_on_a_weekend_is_not_subtracted_twice()
    {
        var start = new DateOnly(2026, 7, 1);
        var end = new DateOnly(2026, 7, 10);
        var holidays = new HashSet<DateOnly> { new(2026, 7, 4) };   // şənbə

        Assert.Equal(8m, AnnualLeavePolicy.CountLeaveDays(start, end, LeaveDayCountMode.WorkingDays, holidays, Weekend));
    }

    /// <summary>
    /// TƏQVİM rejimində bayram YENƏ sayılır — «1–10 iyul» on təqvim günüdür, bayram
    /// olub-olmamasından asılı olmayaraq. Əks halda iki rejim arasındakı fərq itərdi.
    /// </summary>
    [Fact]
    public void Calendar_mode_still_counts_holidays()
    {
        var holidays = new HashSet<DateOnly> { new(2026, 7, 2) };

        Assert.Equal(10m, AnnualLeavePolicy.CountLeaveDays(
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 10),
            LeaveDayCountMode.CalendarDays, holidays, Weekend));
    }

    /// <summary>Bayram təqvimi verilmirsə davranış DƏYİŞMİR — geriyə uyğunluq.</summary>
    [Fact]
    public void Omitting_the_calendar_keeps_the_previous_behaviour()
        => Assert.Equal(
            AnnualLeavePolicy.CountLeaveDays(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 10), LeaveDayCountMode.WorkingDays, null, Weekend),
            AnnualLeavePolicy.CountLeaveDays(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 10), LeaveDayCountMode.WorkingDays, new HashSet<DateOnly>(), Weekend));

    /// <summary>Matris dəsti MƏCBURİDİR — <c>null</c> sükutla «istirahət yoxdur» olmur.</summary>
    [Fact]
    public void A_null_off_day_set_is_rejected_loudly()
        => Assert.Throws<ArgumentNullException>(() => AnnualLeavePolicy.CountLeaveDays(
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 10),
            LeaveDayCountMode.WorkingDays, null, null!));

    // ─────────────── balans ───────────────

    /// <summary>Qalan gün mənfi olmur — «-3 gün» işçi üçün mənasız rəqəmdir.</summary>
    [Fact]
    public void Balance_remaining_never_goes_negative()
    {
        var balance = new AnnualLeaveBalance(
            Guid.NewGuid(), Guid.NewGuid(), 2026,
            EntitledDays: 21m, CarriedOverDays: 5m, UsedDays: 30m);

        Assert.Equal(26m, balance.TotalDays);
        Assert.Equal(0m, balance.RemainingDays);
    }
}
