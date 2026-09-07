using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.AnnualLeave;

/// <summary>
/// FAZA 6 / Y-28 — haqqın hansı ritmlə qazanıldığı (<c>ANNUAL_LEAVE_ACCRUAL_PERIOD</c>).
/// </summary>
public enum AccrualPeriod
{
    /// <summary>İlin əvvəlində bütün haqq bir dəfəyə verilir.</summary>
    Annual = 0,

    /// <summary>Rüblük — ildə 4 dövr.</summary>
    Quarterly = 1,

    /// <summary>Aylıq — ildə 12 dövr.</summary>
    Monthly = 2,
}

/// <summary>
/// FAZA 6 / Y-28 — məzuniyyət günlərinin NECƏ sayildiği (<c>ANNUAL_LEAVE_DAY_COUNT_MODE</c>).
/// </summary>
public enum LeaveDayCountMode
{
    /// <summary>Yalniz iş günləri — şənbə/bazar balansdan çixmir.</summary>
    WorkingDays = 0,

    /// <summary>Təqvim günləri — aralikdaki HƏR gün sayilir.</summary>
    CalendarDays = 1,
}

/// <summary>
/// FAZA 6 / Y-28 — illik məzuniyyət SİYASƏTİ (saf funksiyalar).
///
/// <para>
/// <b>Nə sınmışdı:</b> on <c>ANNUAL_LEAVE_*</c> Root parametrindən yalnız BİRİ
/// (<c>ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY</c>) oxunurdu. Qalanı — baza haqq, staj əlavəsi,
/// köçürmə tavanı, «istifadə et ya itir» son tarixi, accrual ritmi və dərəcəsi — heç bir
/// kod tərəfindən oxunmurdu. Nəticədə <c>AnnualLeaveUseCase.ApproveAsync</c>-in
/// <c>deductedDays</c> parametri ÇAĞIRANDAN gələn sərbəst rəqəm idi: sistem işçinin nə
/// qədər haqqı olduğunu HESABLAMIRDI. Bu, birbaşa PUL/BALANS məsələsidir.
/// </para>
///
/// <para>
/// <b>Niyə saf funksiyalar sinfi (aqreqat deyil):</b> balansın YAZI yolu qəsdən
/// repository-dədir (şərti UPDATE + rowcount ilə yarış həll olunur — bax
/// <see cref="AnnualLeaveBalance"/> şərhi). Siyasəti mutable aqreqata qoysaydıq
/// «oxu → hesabla → yaz» forması qayıdardı və həmin yarış yenidən açılardı.
/// </para>
///
/// <para>
/// <b>Bütün hesablamalar <see cref="decimal"/>-dədir</b> — yarım gün (0.5) real haldır və
/// <c>double</c> yuvarlaqlaşdırma xətası balansda birbaşa pul fərqi verərdi.
/// </para>
/// </summary>
public static class AnnualLeavePolicy
{
    /// <summary>Balans günləri iki onluq rəqəmə yuvarlaqlaşdırılır — DB sütunu da <c>numeric(5,2)</c>-dir.</summary>
    public const int DayDecimals = 2;

    /// <summary>
    /// İşçinin bu il üçün ÜMUMİ haqqı: baza + staj əlavəsi.
    ///
    /// <para>
    /// <b>Staj əlavəsi TAMAMLANMIŞ dövrlərə görədir.</b> 4 il 11 ay işləmiş işçi hələ
    /// 5 illik dövrü BİTİRMƏYİB — «az qalıb» yuvarlaqlaşdırması edilsəydi, iki işçi
    /// arasında bir günlük fərq izah edilə bilməzdi.
    /// </para>
    /// </summary>
    /// <param name="baseDays"><c>ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS</c>.</param>
    /// <param name="hireDate">
    /// İşə qəbul tarixi. <c>null</c> = NAMƏLUM: nə staj əlavəsi, nə proporsional bölgü
    /// tətbiq olunur — uydurma tarixlə hesablamaqdansa baza haqda qalırıq.
    /// </param>
    /// <param name="asOf">Hesablama anı (adətən ilin sonu və ya cari gün).</param>
    /// <param name="seniorityPeriodYears"><c>ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS</c>. 0/mənfi = staj əlavəsi yoxdur.</param>
    /// <param name="seniorityBonusDays">Hər tamamlanmış dövrə düşən əlavə gün.</param>
    /// <param name="seniorityBonusMaxDays">Əlavənin tavanı. 0/mənfi = tavan yoxdur.</param>
    public static decimal EntitlementFor(
        decimal baseDays,
        DateOnly? hireDate,
        DateOnly asOf,
        int seniorityPeriodYears,
        decimal seniorityBonusDays,
        decimal seniorityBonusMaxDays)
    {
        var entitlement = Math.Max(0m, baseDays);

        // ── İŞƏ QƏBUL İLİ ÜÇÜN PROPORSİONAL BÖLGÜ ─────────────────────────────
        //
        // SPEC (ANNUAL_LEAVE_ACCRUAL_PERIOD): «ANNUAL = ilin əvvəlində tam verilir
        // (işə yeni düşəndə İŞƏ QƏBUL TARİXİNƏ GÖRƏ PROPORSİONAL)». Əvvəl baza haqq heç
        // vaxt bölünmürdü: 15 dekabrda işə düşən işçi 21 günlük TAM haqq alırdı və həmin
        // ay 3 həftə məzuniyyətə çıxa bilərdi. Rəqəm bir dəfə balansa yazıldığı üçün
        // səhv növbəti illərə də köçürmə vasitəsilə keçirdi.
        //
        // Bölgü GÜN sayına görədir (`DayNumber` fərqi) — ay saymaq 29 fevralı və müxtəlif
        // uzunluqlu ayları səhv edərdi.
        if (hireDate is DateOnly hired && hired.Year == asOf.Year)
        {
            var yearStart = new DateOnly(asOf.Year, 1, 1);
            var yearEnd = new DateOnly(asOf.Year, 12, 31);
            var daysInYear = yearEnd.DayNumber - yearStart.DayNumber + 1;

            // `hired` ilin başlanğıcından əvvəl ola bilməz (eyni il), lakin `Max` yazmaq
            // gələcəkdə imzanın dəyişməsindən qoruyur.
            var from = hired < yearStart ? yearStart : hired;
            var workedDays = yearEnd.DayNumber - from.DayNumber + 1;
            if (workedDays < 0) workedDays = 0;

            entitlement = entitlement * workedDays / daysInYear;
        }

        // Staj əlavəsi proporsional bölgüdən KƏNARDADIR: ilk ildə onsuz da 0-dır, sonrakı
        // illərdə isə bölgü ümumiyyətlə tətbiq olunmur. İkisini qarışdırmaq eyni rəqəmə
        // iki fərqli qaydanı tətbiq etmək olardı.
        if (hireDate is DateOnly h && seniorityPeriodYears > 0 && seniorityBonusDays > 0m)
        {
            var completedPeriods = CompletedYears(h, asOf) / seniorityPeriodYears;
            var bonus = completedPeriods * seniorityBonusDays;
            if (seniorityBonusMaxDays > 0m) bonus = Math.Min(bonus, seniorityBonusMaxDays);
            entitlement += bonus;
        }

        return Round(entitlement);
    }

    /// <summary>
    /// TAM illər. <c>asOf</c> ildönümündən əvvəldirsə həmin il SAYILMIR.
    /// <para>
    /// 29 fevralda işə düşən işçi üçün adi ildə ildönümü 1 mart sayılır — .NET-in
    /// <c>AddYears</c> davranışı 28 fevral verir və o gün ildönümü SAYILIR. Bu, işçinin
    /// XEYRİNƏ olan tərəfdir və hüquqi cəhətdən daha müdafiə olunandır.
    /// </para>
    /// </summary>
    internal static int CompletedYears(DateOnly hireDate, DateOnly asOf)
    {
        if (asOf < hireDate) return 0;
        var years = asOf.Year - hireDate.Year;
        if (hireDate.AddYears(years) > asOf) years--;
        return Math.Max(0, years);
    }

    /// <summary>İldə neçə accrual dövrü var.</summary>
    public static int PeriodsPerYear(AccrualPeriod period) => period switch
    {
        AccrualPeriod.Annual => 1,
        AccrualPeriod.Quarterly => 4,
        AccrualPeriod.Monthly => 12,
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Naməlum accrual dövrü."),
    };

    /// <summary>
    /// <c>ANNUAL_LEAVE_ACCRUAL_PERIOD</c> mətnindən oxu. Naməlum dəyər SÜKUTLA
    /// <see cref="AccrualPeriod.Annual"/>-a düşmür — səhv konfiqurasiya illik haqqı
    /// bir anda verib balansı 12 dəfə şişirdə bilərdi.
    /// </summary>
    public static AccrualPeriod ParsePeriod(string? raw) => (raw ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "" or "ANNUAL" => AccrualPeriod.Annual,
        "QUARTERLY" => AccrualPeriod.Quarterly,
        "MONTHLY" => AccrualPeriod.Monthly,
        _ => throw new NotSupportedException(
            $"Naməlum ANNUAL_LEAVE_ACCRUAL_PERIOD dəyəri: «{raw}». Gözlənilən: ANNUAL/QUARTERLY/MONTHLY."),
    };

    /// <summary>
    /// Bir dövrə düşən gün.
    /// <para>
    /// <c>ratePerPeriod = 0</c> SENTİNELdir: «illik haqq ÷ dövr sayı». Qəsdən belədir ki,
    /// Root baza haqqı 21-dən 24-ə qaldıranda dərəcə də ÖZÜ dəyişsin — iki ayrı yerdə
    /// saxlanılsaydı biri yenilənməyəndə səssiz uyğunsuzluq yaranardı.
    /// </para>
    /// </summary>
    public static decimal RateFor(decimal entitlement, AccrualPeriod period, decimal ratePerPeriod)
        => ratePerPeriod > 0m ? Round(ratePerPeriod) : Round(entitlement / PeriodsPerYear(period));

    /// <summary>
    /// <paramref name="asOf"/> tarixinə QƏDƏR qazanılmış gün.
    ///
    /// <para>
    /// <b>TAMAMLANMIŞ dövrlərə görə hesablanır</b> — mart ayının ortasında işçi martın
    /// haqqını hələ qazanmayıb. Yarımçıq dövrü proporsional saymaq gündaxili hesablama
    /// tələb edərdi və «bu gün 0.37 gün qazandım» rəqəmi işçi üçün mənasızdır.
    /// </para>
    /// <para>
    /// İllik ritmdə haqq ilin BİRİNCİ günündən tam verilir (dövr elə ilin özüdür).
    /// </para>
    /// <para>
    /// Nəticə haqqı ƏSLA aşmır: yuvarlaqlaşdırma və ya səhv dərəcə ilin sonunda
    /// «22 gün qazandın, 21 haqqın var» kimi izahsız hal yaratmamalıdır.
    /// </para>
    /// </summary>
    public static decimal AccruedByDate(
        decimal entitlement, AccrualPeriod period, decimal ratePerPeriod, int year, DateOnly asOf)
    {
        if (asOf < new DateOnly(year, 1, 1)) return 0m;
        if (asOf > new DateOnly(year, 12, 31)) return Round(entitlement);

        var rate = RateFor(entitlement, period, ratePerPeriod);
        var periods = period switch
        {
            AccrualPeriod.Annual => 1,
            AccrualPeriod.Quarterly => (asOf.Month - 1) / 3 + 1,
            AccrualPeriod.Monthly => asOf.Month,
            _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Naməlum accrual dövrü."),
        };

        return Round(Math.Min(entitlement, rate * periods));
    }

    /// <summary>
    /// Növbəti ilə KÖÇÜRÜLƏN gün.
    /// <para>
    /// Tavanı aşan hissə İTİR və MƏNFİ balans yaranmır — istifadə haqdan çox olsa nəticə 0-dır
    /// («-3 gün köçürüldü» heç bir məna daşımır).
    /// </para>
    /// </summary>
    public static decimal CarryOver(decimal unusedDays, decimal maxCarryDays)
    {
        if (unusedDays <= 0m) return 0m;
        if (maxCarryDays <= 0m) return 0m;
        return Round(Math.Min(unusedDays, maxCarryDays));
    }

    /// <summary>
    /// Növbəti ilə köçürüləcək bazanı verən qalıq: HƏMİN İLİN ÖZ qazanılmış hissəsindən
    /// istifadə edilməmiş gün.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> köçürmə <c>RemainingDays</c>-dən (<c>entitled + carried - used</c>)
    /// hesablanırdı, yəni ƏVVƏLKİ ildən gələn köçürmə növbəti ilə YENİDƏN köçürülürdü.
    /// «İstifadə et ya itir» qaydası beləliklə heç vaxt işləmirdi: yanmalı günlər ildən-ilə
    /// dolanırdı və işçinin balansı süni şəkildə böyüyürdü.
    /// </para>
    /// <para>
    /// <b>Köçürmə ƏVVƏL xərclənir (FIFO):</b> son tarixi olan gün əvvəl istifadə olunmalıdır,
    /// əks halda qayda mənasını itirərdi. Ona görə bu ilin öz haqqından xərclənən hissə
    /// <c>max(0, used - carried)</c>-dır.
    /// </para>
    /// </summary>
    public static decimal OwnYearRemaining(decimal entitledDays, decimal carriedOverDays, decimal usedDays)
    {
        var spentFromOwn = Math.Max(0m, usedDays - Math.Max(0m, carriedOverDays));
        return Round(Math.Max(0m, Math.Max(0m, entitledDays) - spentFromOwn));
    }

    /// <summary>
    /// «İSTİFADƏ ET YA İTİR» son tarixi.
    /// <para>
    /// HR siyasəti həmişə TƏQVİM TARİXİ kimi ifadə olunur («31 mart»), gün sayı kimi yox —
    /// ona görə ay və gün AYRI parametrlərdir. Ayın uzunluğundan artıq gün nömrəsi
    /// (məs. fevralın 31-i) həmin ayın SON gününə sıxılır: konfiqurasiya səhvi tarixi
    /// növbəti aya sürüşdürməməlidir.
    /// </para>
    /// </summary>
    public static DateOnly CarryoverDeadline(int year, int month, int day)
    {
        var safeMonth = Math.Clamp(month, 1, 12);
        var lastDay = DateTime.DaysInMonth(year, safeMonth);
        return new DateOnly(year, safeMonth, Math.Clamp(day, 1, lastDay));
    }

    /// <summary>
    /// Köçürülmüş günlər bu tarixdə hələ İSTİFADƏ EDİLƏ BİLƏRMİ.
    /// <para>
    /// Son tarixin ÖZÜ daxildir: «31 martadək» ifadəsi 31 martı əhatə edir.
    /// </para>
    /// </summary>
    public static bool CarryoverStillUsable(DateOnly asOf, DateOnly deadline) => asOf <= deadline;

    /// <summary>
    /// <c>ANNUAL_LEAVE_DAY_COUNT_MODE</c> mətnindən oxu. <see cref="ParsePeriod"/> kimi
    /// naməlum dəyər SÜKUTLA defolta düşmür — səhv konfiqurasiya işçinin balansindan
    /// həftəsonlarini da çixarardi.
    /// </summary>
    public static LeaveDayCountMode ParseDayCountMode(string? raw)
        => (raw ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "" or "WORKING_DAYS" or "WORKING" => LeaveDayCountMode.WorkingDays,
            "CALENDAR_DAYS" or "CALENDAR" => LeaveDayCountMode.CalendarDays,
            _ => throw new NotSupportedException(
                $"Naməlum ANNUAL_LEAVE_DAY_COUNT_MODE dəyəri: «{raw}». Gözlənilən: WORKING_DAYS/CALENDAR_DAYS."),
        };

    /// <summary>
    /// Balansdan ÇIXILACAQ gün sayi — hər iki uç DAXİLDİR
    /// («1–5 iyul» beş gündür, dörd deyil).
    ///
    /// <para>
    /// <b>Niyə çağirandan GƏLMİR:</b> <c>ApproveAsync</c> əvvəllər <c>deductedDays</c>-i
    /// sərbəst parametr kimi qanəbətər qeyd edirdi — UI-da səhv (və ya qəsdən) yazilmiş
    /// rəqəm işçinin balansindan istənilən qədər gün silə bilərdi. İndi say tarix
    /// araliğindan HESABLANIR.
    /// </para>
    ///
    /// <para>
    /// <b>Rəsmi bayramlar:</b> <paramref name="holidays"/> veriləndə <c>WORKING_DAYS</c>
    /// rejimi onları da çıxarır. Verilmədikdə (təqvim doldurulmayıb) hesablama YENƏ
    /// DÜZGÜNDÜR — sadəcə işçiyə bir az az əlverişlidir. Bu səbəbdən
    /// <see cref="KompasOS.Core.Interfaces.IHolidayCalendar"/> boş dəst qaytarır, istisna
    /// atmır: qoruma öz istifadəçisini cəzalandırmamalıdır (təqvimi doldurulmamış kirayəçidə
    /// məzuniyyət təsdiqi TAM dayanardı).
    /// </para>
    /// </summary>
    /// <param name="offDays">
    /// İşçinin Shift Matrix-dəki İSTİRAHƏT günləri (<c>ShiftAssignment.IsOffDay</c>).
    ///
    /// <para>
    /// <b>Niyə şənbə/bazar DEYİL:</b> SPEC <c>WORKING_DAYS</c> rejimini «Shift Matrix-də
    /// istirahət günü olmayan günlər» kimi təyin edir (ANNUAL_LEAVE_DAY_COUNT_MODE). Bu
    /// metod isə şənbə/bazarı SABİT KODLA istirahət sayırdı — pərakəndə mağazasında isə
    /// həftəsonu ən yüklü iş günüdür və istirahət çərşənbəyə düşür. Nəticədə hər təsdiqdə
    /// balansdan səhv gün silinirdi: həftəsonu işləyən satıcı 2 gün «hədiyyə» alır,
    /// çərşənbə istirahət edən isə istirahət gününü də məzuniyyət kimi ödəyirdi.
    /// </para>
    /// <para>
    /// <b>Planlaşdırılmamış gün İŞ GÜNÜ sayılır</b> (dəstdə yoxdursa). Matris adətən bir
    /// neçə həftə irəli doldurulur; «sətir yoxdursa istirahətdir» qaydası yayın ortasına
    /// verilən sorğunu SIFIR gün çıxımla pulsuz məzuniyyətə çevirərdi.
    /// </para>
    /// </param>
    public static decimal CountLeaveDays(
        DateOnly startDate, DateOnly endDate, LeaveDayCountMode mode,
        IReadOnlySet<DateOnly>? holidays,
        IReadOnlySet<DateOnly> offDays)
    {
        if (offDays is null) throw new ArgumentNullException(nameof(offDays));
        if (endDate < startDate) return 0m;

        // Təqvim rejimində bayram da GÜNdür: «1–10 iyul» on təqvim günüdür, bayram olub-
        // olmamasından asılı olmayaraq. Bayramı burada da çıxarsaydıq, iki rejim arasindaki
        // fərq itərdi.
        if (mode == LeaveDayCountMode.CalendarDays)
            return endDate.DayNumber - startDate.DayNumber + 1;

        var days = 0;
        for (var d = startDate; d <= endDate; d = d.AddDays(1))
        {
            if (offDays.Contains(d)) continue;
            if (holidays is not null && holidays.Contains(d)) continue;
            days++;
        }
        return days;
    }

    private static decimal Round(decimal value)
        => Math.Round(value, DayDecimals, MidpointRounding.AwayFromZero);
}
