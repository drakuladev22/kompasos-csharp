using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Support;

/// <summary>
/// <c>INTER_BRANCH_ALLOWED_ROLES</c> Root parametrinin dəyərləri — filiallar arası danışığı
/// <b>KİM BAŞLADA BİLƏR</b>.
///
/// <para>
/// <b>Niyə rol SİYAHISI deyil, ƏN AŞAĞI ROL:</b> sərbəst CSV («STORE_MANAGER,ADMIN») bir
/// hərflik yazı səhvində qapını sükutla açıb-bağlayardı və heç bir test bunu tutmazdı.
/// İyerarxiya onsuz da mövcuddur (<see cref="RoleGuard"/> — kiçik ordinal = yüksək
/// səlahiyyət), ona görə tək həddi saxlamaq həm daha az səhv verir, həm də «Admin icazəlidir,
/// amma CEO deyil» kimi mənasız konfiqurasiyanı struktur olaraq qeyri-mümkün edir.
/// </para>
///
/// <para>
/// <b>Bu qapı icazə flag-ını ƏVƏZ ETMİR.</b> İşçidə <c>can_contact_support</c> yoxdursa
/// rol həddi nə olursa-olsun danışıq başlamır — rol həddi ONUN ÜSTÜNƏ gələn ikinci
/// süzgəcdir, çünki sahibkar «hər satıcı qonşu filiala yaza bilməsin» deyə bilər.
/// </para>
/// </summary>
public static class InterBranchChatPolicy
{
    /// <summary>Rol həddi YOXDUR — icazə flag-ı olan hər kəs başlada bilər.</summary>
    public const string EveryoneValue = "HAMISI";

    /// <summary>Ən aşağı rol: mağaza müdiri (və ondan yuxarı).</summary>
    public const string StoreManagerValue = "MAĞAZA MÜDİRİ";

    /// <summary>Ən aşağı rol: admin (və ondan yuxarı).</summary>
    public const string AdminValue = "ADMİN";

    /// <summary>Ən aşağı rol: CEO (və Root).</summary>
    public const string CeoValue = "CEO";

    /// <summary>Root paneldəki seçim siyahısı — kataloqla eyni sıra.</summary>
    public const string OptionsCsv = EveryoneValue + "," + StoreManagerValue + "," + AdminValue + "," + CeoValue;

    /// <summary>
    /// Bu rol filiallar arası danışıq BAŞLADA bilərmi.
    ///
    /// <para>
    /// <b>Naməlum dəyər → <see cref="EveryoneValue"/>:</b> səhv yazılmış limit sətri
    /// funksiyanı sükutla söndürsəydi, filiallar bir-birinə yaza bilmədiyini görər, səbəbi
    /// isə heç yerdə görünməzdi. Açıq qalan qapı burada təhlükəsizlik deşiyi deyil —
    /// yazışma onsuz da eyni şirkətin daxilindədir və icazə flag-ı yerindədir.
    /// </para>
    /// </summary>
    public static bool CanStart(string? allowedRolesRaw, SystemRole actorRole)
    {
        var threshold = ParseThreshold(allowedRolesRaw);
        if (threshold is null) return true;

        // RoleGuard semantikası: KİÇİK ordinal = YÜKSƏK səlahiyyət.
        return actorRole <= threshold.Value;
    }

    /// <summary>
    /// Mətndən ən aşağı rolu oxuyur. <c>null</c> = hədd yoxdur (hamı).
    /// </summary>
    public static SystemRole? ParseThreshold(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0) return null;

        if (string.Equals(value, StoreManagerValue, StringComparison.OrdinalIgnoreCase))
            return SystemRole.StoreManager;
        if (string.Equals(value, AdminValue, StringComparison.OrdinalIgnoreCase))
            return SystemRole.Admin;
        if (string.Equals(value, CeoValue, StringComparison.OrdinalIgnoreCase))
            return SystemRole.Ceo;

        // «HAMISI» və naməlum dəyər — hər ikisi hədsiz.
        return null;
    }
}
