namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.2 — Strict Hierarchy Guard.
/// Aktor B işçisinə əməliyyat edə bilsin — <c>priority(actor) &lt; priority(B)</c> STRICT
/// (bərabər DEYİL). Horizontal sui-istifadəni bloklayır: ADMIN başqa ADMIN-ə toxuna bilməz.
///
/// <para>
/// <b>Y-01 düzəlişi:</b> müqayisə əvvəl <c>(int)actor &lt; (int)target</c> idi, yəni
/// <see cref="SystemRole"/> enum-unun 0…6 dəyəri pillə kimi oxunurdu. O halda
/// <c>CanActOn(StoreManager, CameraOperator)</c> <c>true</c> qaytarırdı və Mağaza Meneceri
/// kamera operatoruna toxuna bilirdi. İndi pillə <see cref="RolePriority"/>-dən gəlir və
/// HR_Admin / Mağaza Meneceri / Kamera Nəzarətçisi ÜÇÜ DƏ eyni pillədədir (3) —
/// bir-birinə toxunma bağlıdır. Bax Python <c>authorization.py</c> <c>_DEFAULT_PRIORITIES</c>.
/// </para>
/// </summary>
public static class RoleGuard
{
    /// <summary>
    /// Aktor hədəf-üzərində əməliyyat edə bilər?
    /// <para>
    /// <b>Root üçün İSTİSNA YOXDUR:</b> Python <c>_assert_strict_hierarchy</c>-də ROOT
    /// bərabər-pillə qaydasından azaddır (SEC-006 — tenant-ın ilk Root-u başqa Root-a
    /// toxuna bilsin). C#-da bu istisna QƏSDƏN tətbiq edilmir və mövcud test onu kilidləyir
    /// (<c>CanActOn(Root, Root) == false</c>). Fərq MƏHDUDLAŞDIRICI istiqamətdədir; Root→Root
    /// ssenarisi lazım olarsa AYRICA qərar tələb edir, sükutla açılmamalıdır.
    /// </para>
    /// </summary>
    public static bool CanActOn(SystemRole actor, SystemRole target)
        => RolePriority.Outranks(actor, target);

    /// <summary>Aktor öz-özünə (self) əməliyyat aparmağa cəhd edir?</summary>
    public static bool IsSelfEscalation(System.Guid actorId, System.Guid targetId) => actorId == targetId;
}
