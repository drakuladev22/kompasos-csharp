using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// DB-dən gələn rol kodunu <see cref="SystemRole"/>-a çevirən TƏK mənbə.
/// <para>
/// <b>Nə səhv idi (senior review #1):</b> layihədə 4 ayrı <c>ParseRole</c> implementasiyası
/// vardı və bir-birinə ZİDD idi. <c>MAGAZA_MENECERI</c> kodu üçün ikisi
/// <see cref="SystemRole.StoreManager"/>, biri <see cref="SystemRole.Seller"/>, biri isə
/// <c>null</c> qaytarırdı. Nəticə: HR siyahısında Mağaza Meneceri «Satıcı» görünürdü;
/// <c>SupabasePermissionService</c>-də null rol → sükutlu <c>return</c> → icazənin geri
/// alınması heç nə etmirdi, UI isə «uğurlu» göstərirdi.
/// </para>
/// <para>
/// <b>Niyə belə:</b> KANONİK kodlar Python <c>domain/value_objects/authorization.py</c>
/// <c>SystemRole</c> enum-undan gəlir və AZƏRBAYCANCA-dır
/// (<c>MAGAZA_MENECERI</c>, <c>KAMERA_NEZARETCISI</c>, <c>SATICI</c>). İngiliscə formalar
/// (<c>STORE_MANAGER</c> və s.) yalnız ALIAS-dır — bəzi legacy/miqrasiya sxemlərində belə
/// yazılıb. Hər iki forma burada, bir yerdə tanınır.
/// </para>
/// <para>
/// <b>Fail-closed:</b> naməlum kod üçün <see cref="TryParse"/> <c>false</c> qaytarır —
/// SÜKUTLA <see cref="SystemRole.Seller"/>-ə DÜŞMÜR. Çağıran tərəf CRITICAL log yazıb
/// əməliyyatı rədd etməlidir (bax istifadə yerləri). Bu qəsdən burada log-lamır: domen
/// qatı logger-dən asılı olmamalıdır.
/// </para>
/// </summary>
public static class RoleCodeParser
{
    /// <summary>
    /// Kod → rol. Açarlar <see cref="StringComparer.OrdinalIgnoreCase"/> ilə müqayisə olunur;
    /// giriş <see cref="Normalize"/>-dan keçir (trim + tire/boşluq → alt xətt).
    /// </summary>
    private static readonly FrozenDictionary<string, SystemRole> Aliases =
        new Dictionary<string, SystemRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["ROOT"] = SystemRole.Root,

            ["CEO"] = SystemRole.Ceo,

            ["ADMIN"] = SystemRole.Admin,

            ["HR_ADMIN"] = SystemRole.HrAdmin,
            ["HR"] = SystemRole.HrAdmin,

            // Kanonik (Python) + ingiliscə alias + diakritikli əl yazısı forması.
            ["MAGAZA_MENECERI"] = SystemRole.StoreManager,
            ["STORE_MANAGER"] = SystemRole.StoreManager,
            ["MAĞAZA_MENECERİ"] = SystemRole.StoreManager,

            ["KAMERA_NEZARETCISI"] = SystemRole.CameraOperator,
            ["CAMERA_OPERATOR"] = SystemRole.CameraOperator,
            ["KAMERA_NƏZARƏTÇİSİ"] = SystemRole.CameraOperator,

            ["SATICI"] = SystemRole.Seller,
            ["SELLER"] = SystemRole.Seller,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// SPEC/Python kanonik DB kodları — yazma yolunda bunlar istifadə edilməlidir ki,
    /// alias-lar zamanla çoxalmasın.
    /// </summary>
    private static readonly FrozenDictionary<SystemRole, string> CanonicalCodes =
        new Dictionary<SystemRole, string>
        {
            [SystemRole.Root] = "ROOT",
            [SystemRole.Ceo] = "CEO",
            [SystemRole.Admin] = "ADMIN",
            [SystemRole.HrAdmin] = "HR_ADMIN",
            [SystemRole.StoreManager] = "MAGAZA_MENECERI",
            [SystemRole.CameraOperator] = "KAMERA_NEZARETCISI",
            [SystemRole.Seller] = "SATICI",
        }.ToFrozenDictionary();

    /// <summary>
    /// Tanınan kod üçün <c>true</c>. Naməlum/boş kod üçün <c>false</c> — çağıran fail-closed
    /// davranmalıdır (rədd + CRITICAL log), Seller-ə düşməməlidir.
    /// </summary>
    public static bool TryParse(string? code, out SystemRole role)
    {
        role = default;
        if (string.IsNullOrWhiteSpace(code)) return false;
        return Aliases.TryGetValue(Normalize(code), out role);
    }

    /// <summary>Naməlum kod → <c>null</c>. <see cref="TryParse"/>-ın nullable formasıdır.</summary>
    public static SystemRole? Parse(string? code) => TryParse(code, out var role) ? role : null;

    /// <summary>Rolun kanonik DB kodu (Python <c>SystemRole</c> dəyəri ilə eyni).</summary>
    public static string ToDbCode(SystemRole role) =>
        CanonicalCodes.TryGetValue(role, out var code)
            ? code
            : throw new ArgumentOutOfRangeException(nameof(role), $"Kanonik kodu olmayan rol: {role}");

    /// <summary>Tanınan bütün alias-lar — diaqnostika/test üçün.</summary>
    public static IReadOnlyCollection<string> KnownCodes => Aliases.Keys;

    private static string Normalize(string code) =>
        code.Trim().Replace('-', '_').Replace(' ', '_');
}
