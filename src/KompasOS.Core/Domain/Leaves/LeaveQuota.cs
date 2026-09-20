using System;

namespace KompasOS.Core.Domain.Leaves;

/// <summary>
/// FAZA 6 / Y-24 — sistem fasiləsinin növü (<c>leave_types.break_kind</c>).
///
/// <para>
/// <b>Niyə ayrıca anlayış:</b> hər icazə növü fasilə DEYİL. «Həkimə getmək» adi icazədir və
/// gündəlik sayğaca düşmür; «Nahar» və «Çay» isə sistem fasilələridir və onların gündə neçə
/// dəfə götürülə biləcəyi Root parametridir (<c>LUNCH_BREAK_DAILY_COUNT</c> /
/// <c>TEA_BREAK_DAILY_COUNT</c>). Bu ayrım DB-də də var: <c>leave_types.break_kind</c>
/// NULL ola bilər və <c>ux_leave_types_break_kind</c> hər tenant üçün hər növdən BİR sətrə
/// icazə verir.
/// </para>
/// </summary>
public enum BreakKind
{
    /// <summary>Adi icazə növü — gündəlik fasilə sayğacına düşmür.</summary>
    None = 0,

    /// <summary>Nahar fasiləsi (<c>LUNCH</c>).</summary>
    Lunch = 1,

    /// <summary>Çay fasiləsi (<c>TEA</c>).</summary>
    Tea = 2,
}

public static class BreakKindExtensions
{
    /// <summary>
    /// <c>leave_types.break_kind</c> / <c>daily_break_usage.break_type</c> etiketi.
    /// <see cref="BreakKind.None"/> üçün <c>null</c> — sütun məhz NULL saxlayır.
    /// </summary>
    public static string? ToDbLabel(this BreakKind kind) => kind switch
    {
        BreakKind.None => null,
        BreakKind.Lunch => "LUNCH",
        BreakKind.Tea => "TEA",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Naməlum fasilə növü."),
    };

    /// <summary>
    /// DB etiketindən oxu. Naməlum etiket SÜKUTLA <see cref="BreakKind.None"/>-a düşmür —
    /// belə fallback yeni fasilə növünün limitsiz işləməsi demək olardı.
    /// </summary>
    public static BreakKind FromDbLabel(string? label) => label switch
    {
        null or "" => BreakKind.None,
        "LUNCH" => BreakKind.Lunch,
        "TEA" => BreakKind.Tea,
        _ => throw new NotSupportedException($"Naməlum fasilə növü DB-dən gəldi: {label}"),
    };

    /// <summary>Ekran/mesaj üçün ad.</summary>
    public static string LabelAz(this BreakKind kind) => kind switch
    {
        BreakKind.Lunch => "Nahar fasiləsi",
        BreakKind.Tea => "Çay fasiləsi",
        _ => "İcazə",
    };
}

/// <summary>
/// FAZA 6 / Y-24 + Y-25 — icazə açılışının KVOTA qərarı (saf funksiya).
///
/// <para>
/// <b>Nə sınmışdı:</b> dörd Root parametri —
/// <c>LUNCH_BREAK_DAILY_COUNT</c>, <c>TEA_BREAK_DAILY_COUNT</c> (Y-24) və
/// <c>MONTHLY_LEAVE_MINUTES_LIMIT</c> (Y-25) — heç bir kod tərəfindən OXUNMURDU. Sahibkar
/// «gündə bir nahar» yazırdı, işçi isə istədiyi qədər fasilə götürürdü; aylıq icazə həddi
/// isə yalnız işdən-çıxma RİSK skorlamasında oxunurdu, icazə axınında YOX.
/// </para>
///
/// <para>
/// <b>Niyə saf (state-siz) siyasət:</b> qərar yalnız «hədd» və «istifadə»dən asılıdır.
/// Belə funksiya hər sərhəd halı üçün test edilə bilər; use case isə yalnız məlumatı
/// toplayır. Python <c>break_policy.py</c> ilə eyni bölgü.
/// </para>
/// </summary>
public static class LeaveQuotaPolicy
{
    /// <summary>
    /// Gündəlik fasilə həddi aşılıbmı.
    ///
    /// <param name="dailyLimit">
    /// Root həddi. <b>0 və ya mənfi = HƏDD YOXDUR</b> (limitsiz), qadağa DEYİL. Sıfırı
    /// «qadağan» kimi oxusaydıq, parametri təyin etməmiş hər tenant-da bütün fasilələr
    /// birdən bloklanardı — yəni yenilənmə müştərini dayandırardı.
    /// </param>
    /// <param name="usedToday">Həmin gün ARTIQ başladılmış fasilə sayı.</param>
    /// </summary>
    public static bool IsDailyBreakLimitReached(int dailyLimit, int usedToday)
        => dailyLimit > 0 && usedToday >= dailyLimit;

    /// <summary>
    /// Aylıq icazə dəqiqələri həddi aşılacaqmı.
    ///
    /// <para>
    /// <b>Yoxlama AÇILIŞDA aparılır və TƏLƏB OLUNAN dəqiqə nəzərə alınır</b> — yalnız
    /// istifadə olunmuşa baxsaydıq, həddi 1 dəqiqə qalmış işçi 3 saatlıq icazə aça bilərdi
    /// və hədd yalnız GERİYƏ dönük görünərdi.
    /// </para>
    ///
    /// <param name="monthlyLimitMinutes">Root həddi. 0 və ya mənfi = hədd yoxdur.</param>
    /// <param name="usedMinutes">Bu ayda təsdiqlənmiş icazələrin cəmi.</param>
    /// <param name="requestedMinutes">Açılan icazənin gözlənilən müddəti.</param>
    /// </summary>
    public static bool WouldExceedMonthlyLimit(int monthlyLimitMinutes, int usedMinutes, int requestedMinutes)
    {
        if (monthlyLimitMinutes <= 0) return false;
        if (usedMinutes < 0) usedMinutes = 0;
        if (requestedMinutes < 0) requestedMinutes = 0;
        return usedMinutes + requestedMinutes > monthlyLimitMinutes;
    }

    /// <summary>
    /// Qalan aylıq dəqiqə — istifadəçiyə göstərilən rəqəm. Hədd yoxdursa <c>null</c>.
    /// <para>
    /// Mənfi qalıq 0-a sıxılır: hədd sonradan aşağı salınıbsa «−40 dəqiqəniz var» yazmaq
    /// istifadəçini çaşdırardı.
    /// </para>
    /// </summary>
    public static int? RemainingMonthlyMinutes(int monthlyLimitMinutes, int usedMinutes)
        => monthlyLimitMinutes <= 0 ? null : Math.Max(0, monthlyLimitMinutes - Math.Max(0, usedMinutes));

    /// <summary>
    /// İki çıxış arasındakı SOYUMA MÜDDƏTİNDƏN qalan dəqiqə. <b>0 = qapı yoxdur</b>
    /// (ya hədd təyin edilməyib, ya da müddət dolub).
    ///
    /// <para>
    /// <b>Niyə bu hədd bloklayır, gündəlik say isə yox:</b> gündəlik say və aylıq dəqiqə
    /// keçmişə baxan mühasibat hədləridir — aşılması işi dayandırmamalıdır (SPEC 10843 /
    /// 10908 / 11530). Soyuma isə davranış qapısıdır: onun YEGANƏ işi növbəti çıxışı
    /// gecikdirməkdir, bloklamasa tamamilə mənasız olardı.
    /// </para>
    ///
    /// <para>
    /// <b>Yuxarı yuvarlaqlaşma:</b> 29 dəq 1 san keçəndə aşağı yuvarlaqlaşsaydıq, ekran
    /// «0 dəqiqə qalıb» yazıb yenə də bloklayardı.
    /// </para>
    ///
    /// <para>
    /// <b>Gələcək möhür:</b> sonuncu qayıdış indiki andan SONRA görünürsə (əl ilə vaxt
    /// düzəlişi və ya saat sürüşməsi) keçən vaxt 0 sayılır, mənfi yox — mənfi saysaydıq,
    /// vaxtı irəli yazmaq soyumanı SIFIRLAYARDI, yəni qapı əl düzəlişi ilə açılardı.
    /// </para>
    /// </summary>
    /// <param name="cooldownMinutes">
    /// <c>BREAK_COOLDOWN_MINUTES</c> Root parametri. <b>0 və ya mənfi = qapı yoxdur</b> —
    /// eyni qayda <see cref="IsDailyBreakLimitReached"/>-də: təyin edilməmiş parametr
    /// heç kimi bloklamamalıdır.
    /// </param>
    /// <param name="lastLeaveEndedAt">
    /// İşçinin sonuncu bağlanmış icazəsinin qayıdış anı; heç biri yoxdursa <c>null</c>
    /// (günün ilk çıxışı heç vaxt soyumada olmur).
    /// </param>
    /// <param name="now">Server vaxtı (<c>IServerClock</c>) — klient saatı DEYİL.</param>
    public static int CooldownRemainingMinutes(
        int cooldownMinutes, DateTimeOffset? lastLeaveEndedAt, DateTimeOffset now)
    {
        if (cooldownMinutes <= 0) return 0;
        if (lastLeaveEndedAt is not DateTimeOffset last) return 0;

        var elapsed = now - last;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

        var remaining = TimeSpan.FromMinutes(cooldownMinutes) - elapsed;
        return remaining <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(remaining.TotalMinutes);
    }

    /// <summary>
    /// SOYUMA QƏRARI — ümumi qayda + istənilən fasilə növünün ÖZ qaydası birlikdə.
    ///
    /// <para>
    /// <b>Niyə iki qat, yalnız növ üzrə deyil:</b> soyuma hər növ üçün ayrıca sayılsaydı,
    /// «nahar → çay → nahar → çay» növbələşməsi qapını TAMAMİLƏ yan keçərdi — hər dəfə
    /// başqa növün sayğacına baxılardı və heç biri dolmazdı. Gündəlik say bu boşluğu
    /// bağlamır, çünki o, SPEC-ə görə yalnız xəbərdarlıq edir. Ona görə ümumi qayda
    /// (bütün icazələr arasında minimum ara) DÖŞƏMƏ kimi qalır, növ qaydası isə onun
    /// üstünə daha uzun ara qoya bilir.
    /// </para>
    ///
    /// <para>
    /// <b>Yalnız ÖZ növü:</b> nahar istəyən işçi çayın soyumasına düşmür və əksinə.
    /// «Ayrı cooldown» məhz bunu bildirir.
    /// </para>
    ///
    /// <para>
    /// İki qayda eyni anda aktiv olanda UZUN olan qaytarılır — qısasını göstərsəydik,
    /// işçi gözləyib yenidən rədd alardı.
    /// </para>
    /// </summary>
    /// <param name="requestedKind">
    /// Açılmaq istənən icazənin növü. <see cref="BreakKind.None"/> (adi icazə, məs.
    /// «Həkimə getmək») üçün YALNIZ ümumi qayda tətbiq olunur.
    /// </param>
    public static BreakCooldownDecision EvaluateCooldown(
        BreakKind requestedKind,
        BreakCooldownLimits limits,
        BreakCooldownWindows windows,
        DateTimeOffset now)
    {
        var decision = new BreakCooldownDecision(
            CooldownRemainingMinutes(limits.AnyLeaveMinutes, windows.AnyLeaveEnd, now),
            BreakKind.None);

        var (kindMinutes, kindEnd) = requestedKind switch
        {
            BreakKind.Lunch => (limits.LunchMinutes, windows.LunchEnd),
            BreakKind.Tea => (limits.TeaMinutes, windows.TeaEnd),
            _ => (0, (DateTimeOffset?)null),
        };

        var kindRemaining = CooldownRemainingMinutes(kindMinutes, kindEnd, now);
        return kindRemaining > decision.RemainingMinutes
            ? new BreakCooldownDecision(kindRemaining, requestedKind)
            : decision;
    }
}

/// <summary>
/// Soyuma hədləri (Root parametrləri). Hər biri üçün <b>0 = qapı yoxdur</b>.
/// </summary>
/// <param name="AnyLeaveMinutes">
/// <c>BREAK_COOLDOWN_MINUTES</c> — BÜTÜN icazələr arasında minimum ara (döşəmə qayda).
/// </param>
/// <param name="LunchMinutes"><c>LUNCH_BREAK_COOLDOWN_MINUTES</c> — iki nahar arasında.</param>
/// <param name="TeaMinutes"><c>TEA_BREAK_COOLDOWN_MINUTES</c> — iki çay fasiləsi arasında.</param>
public readonly record struct BreakCooldownLimits(
    int AnyLeaveMinutes, int LunchMinutes, int TeaMinutes);

/// <summary>
/// İşçinin sonuncu qayıdış anları — ümumi və hər fasilə növü üzrə ayrıca.
/// Heç bir bağlanmış sətir yoxdursa <c>null</c> (ilk çıxış heç vaxt soyumada olmur).
/// </summary>
public readonly record struct BreakCooldownWindows(
    DateTimeOffset? AnyLeaveEnd, DateTimeOffset? LunchEnd, DateTimeOffset? TeaEnd);

/// <summary>
/// Soyuma qərarı: nə qədər qalıb və HANSI qayda bloklayır.
/// </summary>
/// <param name="RemainingMinutes">Qalan dəqiqə (yuxarı yuvarlaqlaşdırılmış). 0 = qapı açıqdır.</param>
/// <param name="BlockingRule">
/// Bloklayan qayda: <see cref="BreakKind.Lunch"/>/<see cref="BreakKind.Tea"/> — həmin növün
/// öz soyuması; <see cref="BreakKind.None"/> — ümumi qayda (bütün icazələr).
/// <see cref="RemainingMinutes"/> 0 olanda bu sahənin mənası yoxdur.
/// </param>
public readonly record struct BreakCooldownDecision(int RemainingMinutes, BreakKind BlockingRule)
{
    public bool IsBlocked => RemainingMinutes > 0;
}
