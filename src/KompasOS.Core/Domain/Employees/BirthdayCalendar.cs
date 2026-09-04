using System;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// Ad günü təqvimi — <b>İLDƏN ASILI OLMAYAN</b> (ay-gün) hesablamalar.
///
/// <para>
/// <b>Niyə ayrıca saf sinif:</b> «yaxınlaşan ad günləri» sualının bütün çətinliyi İL
/// SƏRHƏDİNDƏDİR — 28 dekabrda 3 yanvar ad günü hələ də «yaxınlaşan»dır. Bu qaydanı SQL-in
/// içində yazsaydıq, onu yalnız canlı baza ilə yoxlamaq olardı; burada isə vahid testlə
/// kilidlənir. SQL yalnız KOBUD süzgəc verir (<see cref="BirthdayWindow"/>), dəqiq gün
/// fərqi və sıralama bu sinifdə hesablanır.
/// </para>
/// <para>
/// <b>Doğum İLİ heç bir metoda ötürülmür.</b> Yaş həssas sahədir və işçi ana ekranında
/// GÖSTƏRİLMİR (<c>EmployeeProfileUseCase</c> icazə süzgəci ilə eyni qayda) — imzalar
/// yalnız ay/gün qəbul edir ki, il təsadüfən sızmasın.
/// </para>
/// </summary>
public static class BirthdayCalendar
{
    /// <summary>
    /// «Ay-gün» müqayisə açarı: <c>ay * 100 + gün</c> (28 dekabr → 1228, 3 yanvar → 103).
    /// <para>
    /// Açar <c>(ay, gün)</c> cütü ilə EYNİ sıra verir (monoton), ona görə aralıq müqayisəsi
    /// (<c>BETWEEN</c>) düzgün işləyir — aradakı boşluqlar (məsələn 132–199) heç bir real
    /// tarixə uyğun gəlmir, yəni nəticəyə təsir etmir.
    /// </para>
    /// </summary>
    public static int MonthDayKey(int month, int day) => (month * 100) + day;

    /// <summary>
    /// Bu gündən <paramref name="lookaheadDays"/> gün irəliyə qədər olan ay-gün pəncərəsi.
    /// <para>
    /// <b>İl sərhədi:</b> pəncərə dekabrdan yanvara keçirsə <see cref="BirthdayWindow.WrapsYear"/>
    /// <c>true</c> olur və şərt <c>BETWEEN</c>-dən <c>(key &gt;= from OR key &lt;= to)</c>-a
    /// çevrilir. Əks halda 28 dekabrda 3 yanvar ad günü İTƏRDİ.
    /// </para>
    /// <para>
    /// <paramref name="lookaheadDays"/> mənfi olarsa 0 kimi (yalnız bu gün) oxunur; bir ildən
    /// böyük olarsa pəncərə BÜTÜN ilə bərabərləşdirilir — əks halda «bir dəfədən çox dolanan»
    /// aralıq yaranardı və şərt sükutla mənasını itirərdi.
    /// </para>
    /// </summary>
    public static BirthdayWindow WindowFor(DateOnly today, int lookaheadDays)
    {
        if (lookaheadDays < 0) lookaheadDays = 0;
        if (lookaheadDays >= 365)
            return new BirthdayWindow(MonthDayKey(1, 1), MonthDayKey(12, 31), WrapsYear: false);

        var last = today.AddDays(lookaheadDays);
        return new BirthdayWindow(
            MonthDayKey(today.Month, today.Day),
            MonthDayKey(last.Month, last.Day),
            WrapsYear: last.Year > today.Year);
    }

    /// <summary>Ay-gün pəncərəyə düşürmü (SQL şərtinin C# güzgüsü — testlər üçün).</summary>
    public static bool IsInWindow(BirthdayWindow window, int month, int day)
    {
        var key = MonthDayKey(month, day);
        return window.WrapsYear
            ? key >= window.FromMonthDay || key <= window.ToMonthDay
            : key >= window.FromMonthDay && key <= window.ToMonthDay;
    }

    /// <summary>
    /// Ad gününün NÖVBƏTİ qeyd olunacağı tarix. Bu il artıq keçibsə gələn il qayıdır —
    /// il sərhədinin yeganə mənbəyi budur.
    /// <para>
    /// <b>29 fevral:</b> uzun olmayan ildə həmin gün YOXDUR. Qeyd günü ayın SON gününə
    /// (28 fevral) çəkilir, marta sürüşdürülmür: ad günü fevral ayının faktıdır və mart
    /// ayında göstərilməsi işçi üçün səhv görünərdi. Nəticədə uzun olmayan illərdə də
    /// ad günü GÖRÜNÜR — atılmır.
    /// </para>
    /// </summary>
    public static DateOnly NextOccurrence(DateOnly today, int month, int day)
    {
        RequireMonthDay(month, day);
        var thisYear = ClampToMonth(today.Year, month, day);
        return thisYear >= today ? thisYear : ClampToMonth(today.Year + 1, month, day);
    }

    /// <summary>Ad gününə neçə gün qalıb (bu gündürsə <c>0</c>).</summary>
    public static int DaysUntil(DateOnly today, int month, int day) =>
        NextOccurrence(today, month, day).DayNumber - today.DayNumber;

    private static DateOnly ClampToMonth(int year, int month, int day) =>
        new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    private static void RequireMonthDay(int month, int day)
    {
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), month, "Ay 1..12 aralığında olmalıdır.");
        // 29 fevral kimi «yalnız uzun ildə mövcud» günlər BURADA rədd edilmir — yuxarı hədd
        // 31-dir, ay-spesifik yoxlama `ClampToMonth`-un işidir.
        if (day is < 1 or > 31)
            throw new ArgumentOutOfRangeException(nameof(day), day, "Gün 1..31 aralığında olmalıdır.");
    }
}

/// <summary>
/// İldən asılı olmayan ay-gün pəncərəsi. <see cref="WrapsYear"/> <c>true</c> olduqda
/// aralıq dekabrdan yanvara keçir və şərt <c>OR</c> ilə qurulur.
/// </summary>
public readonly record struct BirthdayWindow(int FromMonthDay, int ToMonthDay, bool WrapsYear);
