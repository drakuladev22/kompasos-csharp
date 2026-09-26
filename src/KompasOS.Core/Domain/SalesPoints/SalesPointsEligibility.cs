using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.SalesPoints;

/// <summary>
/// Kimin satış xalı VAR — Satıcı və Mağaza meneceri (sahibin qərarı, 2026-09-26).
///
/// <para>
/// <b>Nə sınmışdı:</b> «Xallar» kartı hər işçinin kabinetində görünürdü — CEO, HR, kamera
/// operatoru da «0 xal · Növbəti mükafat» görürdü. Xal isə satışdan gəlir
/// (<c>points_ledger.sales_transaction_id</c>) və satışı yalnız mağaza pilləsi edir; qalan
/// rollar üçün kart mənasız sıfırdır və «məndən xal gözlənilir?» sualını doğururdu.
/// </para>
///
/// <para>
/// <b>Niyə Root parametri DEYİL:</b> bu, ədəd/hədd deyil, xalın TƏRİFİDİR — «xal satışa görə
/// verilir». Rolu satış etməyən işçiyə xal kartını açmaq tərifi dəyişməz, sadəcə boş kart
/// göstərərdi. Yeni satış vəzifəsi yaradılanda o, <paramref name="isStoreTierPosition"/>
/// bayrağı ilə (vəzifə kataloqunda «mağaza pilləsi») avtomatik daxil olur.
/// </para>
/// </summary>
public static class SalesPointsEligibility
{
    /// <param name="role">İşçinin effektiv sistem rolu.</param>
    /// <param name="isStoreTierPosition">
    /// Vəzifənin öz «mağaza pilləsi» bayrağı (<c>Position.IsStoreTier</c>) — xüsusi adlı
    /// satış vəzifələri (məs. «Kassir») üçün. Anti-fraud qaydası da eyni iki mənbəyə baxır
    /// (<c>EffectivePermissionSet</c>), yəni «mağaza pilləsi» sistemdə bir mənadadır.
    /// </param>
    public static bool Applies(SystemRole role, bool isStoreTierPosition = false) =>
        isStoreTierPosition || role.IsStoreTier();
}
