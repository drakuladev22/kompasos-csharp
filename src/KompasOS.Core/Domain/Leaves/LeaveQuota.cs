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
}
