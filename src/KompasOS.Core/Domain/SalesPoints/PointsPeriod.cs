using System;

namespace KompasOS.Core.Domain.SalesPoints;

/// <summary>
/// SPEC bölmə 6 — 6 aylıq xal dövrü, <c>[Start, End)</c> yarı-açıq aralıq
/// (Python <c>value_objects/gamification.py::PointsPeriod</c> köçürməsi).
///
/// <para>
/// <b>⚠️ BALANS ARTIQ BU DÖVRƏ BAĞLI DEYİL (sahibin qaydası 2026-09-28):</b> «satıcı hədiyyə
/// götürməsə xallar olduğu kimi qalacaq, sonrakı ayın satışından gələn xal üstünə gələcək».
/// Kart və hədiyyə balansı indi KUMULYATİVDİR
/// (<c>SupabasePointsEntryRepository.CardSummarySql</c>), DB-dəki 6 aylıq sıfırlama funksiyası
/// isə <c>027-kpi-rewards.sql</c> ilə heç nə etməyən funksiyaya çevrilib. Tip qalır, çünki
/// köhnə per-əməliyyat xal sətirlərinin <c>period_start</c>-ı və port imzaları ona istinad edir.
/// Aşağıdakı mətn tarixi qeyddir — sıfırlamanı qaytarmaq sahibin qərarına ziddir.
/// </para>
/// <para>
/// <b>Balans «bütün sətirlərin cəmi» DEYİL, «CARİ DÖVRÜN sətirlərinin cəmi»dir.</b>
/// 6 aylıq sıfırlanma məhz belə işləyir: <c>points_ledger</c> sətirləri SİLİNMİR (bölmə 6-nın
/// «orijinal əməliyyat qeydi silinmir» qaydası sıfırlanmaya da şamildir) — sadəcə dövr dəyişir.
/// Ona görə hər oxu <c>period_start</c> sütununa görə süzülür.
/// </para>
/// <para>
/// <b>1 Yanvar / 1 İyul TƏNZİMLƏNƏN limit DEYİL</b> və <c>system_limits</c>-ə çıxarılmır:
/// mühasibatlıq dövrü bu iki nöqtəyə bağlıdır. Root-dan idarə olunsaydı bir tenant-da iyunda,
/// digərində avqustda sıfırlanma olardı və «xalım niyə itdi?» sualının hər tenant üçün ayrı
/// cavabı olardı. Tənzimlənən olan yalnız bildiriş qabaqcadanlığıdır
/// (<c>SALES_POINTS_RESET_NOTICE_DAYS</c>) — o, bu tipin işi deyil.
/// </para>
/// <para>
/// <b>Yarı-açıq aralıq sərhəd səhvini bağlayır:</b> 30 iyun 23:59-da qazanılan xal birinci,
/// 1 iyul 00:00-dakı isə ikinci dövrə düşür — heç bir an İKİ dövrə birdən aid olmur.
/// </para>
/// </summary>
public readonly record struct PointsPeriod(DateOnly Start, DateOnly End)
{
    /// <summary>Sıfırlanma ayları — 1 Yanvar və 1 İyul (bölmə 6).</summary>
    public const int FirstResetMonth = 1;
    public const int SecondResetMonth = 7;

    /// <summary>Verilmiş günün aid olduğu dövr.</summary>
    public static PointsPeriod Containing(DateOnly day) =>
        day.Month < SecondResetMonth
            ? new PointsPeriod(new DateOnly(day.Year, FirstResetMonth, 1), new DateOnly(day.Year, SecondResetMonth, 1))
            : new PointsPeriod(new DateOnly(day.Year, SecondResetMonth, 1), new DateOnly(day.Year + 1, FirstResetMonth, 1));

    /// <summary>Bu dövrün xallarının sıfırlanacağı gün — növbəti dövrün başlanğıcı.</summary>
    public DateOnly ResetOn => End;

    public bool Contains(DateOnly day) => day >= Start && day < End;
}
