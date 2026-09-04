using System;

namespace KompasOS.Core.Domain.SalesPoints;

/// <summary>
/// Kiosk «Xal Balansım» kartının BİR aqreqat sorğudan gələn nəticəsi
/// (Python <c>screen_data.points_balance_summary</c> + <c>_next_reward_gap</c> köçürməsi).
/// <para>
/// <b>Niyə ayrıca tip, <see cref="PointsEntry"/> siyahısı DEYİL:</b> kart üç RƏQƏM göstərir,
/// sətir siyahısı yox. Bütün ledger sətirlərini şəbəkədən keçirib yaddaşda toplamaq bir dövr
/// üçün minlərlə sətir demək olardı — cəm DB tərəfində hesablanır (tək aqreqat sorğu, N+1 yox).
/// </para>
/// <para>
/// <b>Sahələr XAM FAKTdır, hesablanmış rəqəm deyil:</b> <see cref="ToNextReward"/> burada
/// törənir ki, düstur TƏK yerdə yaşasın — Python-da «Xallarım» ekranı ilə kiosk kartı eyni
/// funksiyanı paylaşır, çünki ikisi ayrı yazılsaydı biri dəyişəndə digəri arxada qalar və
/// eyni işçi iki fərqli rəqəm görərdi.
/// </para>
/// </summary>
/// <param name="AvailablePoints">Cari dövrdə qazanılmış xal MİNUS mükafat sorğuları ilə
/// bloklanmış xal. Mənfi ola bilməz: kataloq qiyməti sonradan qalxsa bloklanmış cəm
/// qazanılandan çox görünə bilər — bu halda dəyər 0-a məhdudlaşdırılır (Python ilə eyni).</param>
/// <param name="MonthlyDelta">Bu TƏQVİM ayında qazanılan xal — kart aylıq tempi göstərir.
/// Dövr (6 aylıq) DEYİL: balans onsuz da dövrə görə hesablanır.</param>
/// <param name="NextRewardCost">«Növbəti mükafat»ın qiyməti. Balansı hələ ÇATMAYAN ən UCUZ
/// mükafat; hamısı əlçatandırsa ən BAHALI (ölçən 100% dolu görünsün). Aktiv mükafat kataloqu
/// BOŞDURSA <c>null</c> — sıfır YAZILMIR, çünki «0 xal qalıb» «mükafat kataloqu yoxdur»
/// halında işçiyə mövcud olmayan bir hədəfin tutulduğunu deyərdi.</param>
public sealed record PointsCardSummary(int AvailablePoints, int MonthlyDelta, int? NextRewardCost)
{
    /// <summary>Növbəti mükafata qalan xal. Kataloq boşdursa 0 — çağıran bu halı
    /// <see cref="NextRewardCost"/> <c>null</c> olması ilə ayırd edir və kartda hədəf
    /// GÖSTƏRMİR (bax <c>EmployeeHomeDataLoader.LoadPointsAsync</c>).</summary>
    public int ToNextReward =>
        NextRewardCost is int cost ? Math.Max(0, cost - AvailablePoints) : 0;

    /// <summary>Mənbə hələ heç bir sətir yazmayıb — kartda «0 xal» göstərilir, LAKİN bu,
    /// «mənbə qoşulmayıb» ilə eyni şey deyil (o hal istisna ilə bildirilir).</summary>
    public static PointsCardSummary Empty { get; } = new(0, 0, null);
}
