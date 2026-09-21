using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Rolun İSTİFADƏÇİYƏ göstərilən adı — açılan siyahıların və cədvəllərin TƏK mənbəyi.
///
/// <para>
/// <b>Nə sınmışdı:</b> ekranlarda rol <c>summary.Role.ToString()</c> ilə yazılırdı, yəni
/// istifadəçi <c>HrAdmin</c>, <c>StoreManager</c>, <c>CameraOperator</c> görürdü — proqramın
/// qalan hissəsi tam azərbaycanca olduğu halda. «Vəzifə dəyişdir» dialoqu isə daha da irəli
/// gedib rol kodunu ƏL İLƏ yazdırırdı («Yeni rol kodu daxil edin. Yol verilənlər: Admin,
/// HrAdmin, …»): istifadəçi C# enum adını hərfi-hərfinə köçürməli idi, səhv yazsa
/// «Rol tanınmadı» alırdı.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="RoleCodeParser"/>-ə əlavə edilmədi:</b> o sinif DB KODLARI ilə işləyir
/// (<c>MAGAZA_MENECERI</c>) və onun kodları sxem müqaviləsidir — dəyişsə baza oxunmaz olur.
/// Ekran adı isə sırf mətndir və sərbəst redaktə oluna bilər. İkisini bir sinifdə
/// saxlasaydıq, «adı düzəldirəm» niyyəti ilə edilən dəyişiklik DB kodunu sındıra bilərdi.
/// </para>
///
/// <para>
/// <b>Niyə <c>system_limits</c>-də deyil:</b> rol adları hədd/taymaut deyil — 7 sistem rolu
/// SPEC-in özündə sabitdir. Müştəriyə xas vəzifə lazım olanda o, <c>positions</c> cədvəlində
/// öz adı ilə yaradılır və <see cref="Describe"/> həmin adı olduğu kimi göstərir
/// (CLAUDE.md §5 — «Root parametri DEYİL» halı).
/// </para>
/// </summary>
public static class RoleDisplayName
{
    private static readonly FrozenDictionary<SystemRole, string> Labels =
        new Dictionary<SystemRole, string>
        {
            // «Təchizatçı»/«şirkət sahibi» qeydləri qəsdən saxlanılır: Root ilə CEO-nu
            // qarışdırmaq layihədə ən tez-tez edilən səhvdir (bax `SystemRole` şərhi),
            // və vəzifə təyin edən adam məhz bu dialoqda seçim edir.
            [SystemRole.Root] = "Root (təchizatçı)",
            [SystemRole.Ceo] = "CEO (şirkət sahibi)",
            [SystemRole.Admin] = "Administrator",
            [SystemRole.HrAdmin] = "HR Admini",
            [SystemRole.StoreManager] = "Mağaza Meneceri",
            [SystemRole.CameraOperator] = "Kamera Nəzarətçisi",
            [SystemRole.Seller] = "Satıcı",
        }.ToFrozenDictionary();

    /// <summary>Sistem rolunun azərbaycanca adı.</summary>
    public static string For(SystemRole role) =>
        Labels.TryGetValue(role, out var label) ? label : role.ToString();

    /// <summary>
    /// Rol KODUNUN ekran adı. Kod tanınmırsa (custom vəzifə, legacy sətir) kodun ÖZÜ
    /// qaytarılır — boş sətir qaytarsaydıq, cədvəldə vəzifə sütunu boş görünərdi və
    /// istifadəçi işçinin ümumiyyətlə vəzifəsi olmadığını düşünərdi.
    /// </summary>
    public static string Describe(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "(vəzifə təyin edilməyib)";
        if (RoleCodeParser.TryParse(code, out var role)) return For(role);

        // İKİNCİ cəhd: enum ADI («Ceo», «HrAdmin»). Bəzi cədvəllər rolu DB kodu ilə deyil,
        // `SystemRole.ToString()` ilə saxlayır (məs. `executive_digest_configs.recipient_role`)
        // — bu, `RoleCodeParser` alias-larına DÜŞMÜR, çünki o, sxem kodları üçündür.
        //
        // Burada sərbəst davranmaq TƏHLÜKƏSİZDİR: bu sinif yalnız ekran mətni verir,
        // heç bir icazə qərarı ona söykənmir. Qərar yollarında `RoleCodeParser` fail-closed
        // qalır və bu metod oraya qarışmır.
        if (Enum.TryParse<SystemRole>(code.Trim(), ignoreCase: true, out var byName))
            return For(byName);

        return code.Trim();
    }

    /// <summary>
    /// İşçi sətri üçün ekran adı: custom vəzifə kodu varsa ondan, yoxdursa sistem rolundan.
    ///
    /// <para>
    /// <b>Niyə ayrıca metod:</b> eyni iki sətirlik məntiq beş ekranda təkrarlanırdı
    /// (<c>e.Position ?? e.Role.ToString()</c>) və hər biri ayrıca səhv edirdi — biri
    /// kodu XAM göstərirdi («HR_Admin»), digəri C# enum adını. Tək funksiya olanda
    /// düzəliş bir yerdədir.
    /// </para>
    /// </summary>
    public static string ForEmployee(string? positionCode, SystemRole role)
        => string.IsNullOrWhiteSpace(positionCode) ? For(role) : Describe(positionCode);

    /// <summary>
    /// Açılan siyahı üçün hazır cütlər: rol + ekran adı, iyerarxiya sırası ilə
    /// (Root → Satıcı). Sıra <see cref="SystemRole"/>-un öz say dəyərindəndir, yəni
    /// siyahı həmişə səlahiyyət azalan qaydada görünür.
    /// </summary>
    public static IReadOnlyList<(SystemRole Role, string Label)> OptionsFor(
        IEnumerable<SystemRole> roles)
    {
        if (roles is null) throw new ArgumentNullException(nameof(roles));
        var list = new List<(SystemRole, string)>();
        foreach (var r in roles) list.Add((r, For(r)));
        list.Sort((a, b) => ((int)a.Item1).CompareTo((int)b.Item1));
        return list;
    }
}
