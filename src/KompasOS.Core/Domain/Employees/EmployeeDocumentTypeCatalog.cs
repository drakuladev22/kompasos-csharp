using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// İşçi sənədi növlərinin TƏKLİF kataloqu — UI-dakı açılan siyahının mənbəyi.
///
/// <para>
/// <b>Nə sınmışdı:</b> «İşçi sənədləri» ekranında sənəd əlavə edərkən növ SƏRBƏST MƏTN
/// kimi soruşulurdu («Növ kodu (MUQAVILE, SAGLAMLIQ, SERTIFIKAT, ...)»). Nəticə:
/// eyni sənəd üç filialda «MUQAVILE», «MÜQAVİLƏ» və «muqavile» kimi yazılırdı.
/// <see cref="EmployeeDocument.DocType"/> isə yaradılışdan sonra DƏYİŞMİR — yəni yazı
/// səhvi düzəldilə də bilmirdi, yalnız sətri deaktiv edib yenisini yaratmaqla.
/// Uyğunluq hesabatı (<c>DocumentRuleEvaluator</c>) növə görə qruplaşdırdığı üçün bu
/// dağılma birbaşa YANLIŞ hesabat verirdi.
/// </para>
///
/// <para>
/// <b>Niyə enum DEYİL:</b> domen qəsdən sərbəst sətir saxlayır. Enum etsəydik, kataloqda
/// olmayan KÖHNƏ sətirlər (artıq bazada olanlar) oxunanda partlayardı — və hər yeni sənəd
/// növü üçün proqramın yenilənməsi tələb olunardı. Kataloq yalnız <b>təklif</b> edir:
/// siyahıda olmayan növ «Digər» yolu ilə hələ də daxil edilə bilər.
/// </para>
///
/// <para>
/// <b>Niyə Core-da, UI-da deyil:</b> eyni siyahı həm açılan siyahını doldurur, həm də
/// <see cref="TryDescribe"/> ilə mövcud sətirlərin ekran adını verir. İki yerdə saxlansaydı
/// biri digərindən sürüşərdi.
/// </para>
///
/// <para>
/// <b>Niyə <c>system_limits</c>-də deyil:</b> bu, hədd və ya taymaut deyil — sənəd
/// növlərinin adları qanunvericilik/kadr terminologiyasıdır və Root panelindən
/// dəyişdirilməsi mənasızdır. Müştəriyə xas növ lazım olduqda «Digər» yolu var
/// (CLAUDE.md §5 — «Root parametri DEYİL» halı).
/// </para>
/// </summary>
public static class EmployeeDocumentTypeCatalog
{
    /// <summary>Bir kataloq sətri: sabit kod + ekran adı + adətən müddəti olub-olmaması.</summary>
    /// <param name="Code">Bazada saxlanan sabit kod (BÖYÜK hərflərlə, ASCII).</param>
    /// <param name="Label">İstifadəçiyə göstərilən ad.</param>
    /// <param name="UsuallyExpires">
    /// Bu növ adətən müddətlidirmi. Tarix seçimi dialoqunun DEFOLTUNU təyin edir —
    /// MƏCBURİYYƏT deyil, çünki müddətsiz müqavilə də real haldır.
    /// </param>
    public sealed record DocumentTypeEntry(string Code, string Label, bool UsuallyExpires);

    /// <summary>«Siyahıda yoxdur» yolu — istifadəçi öz kodunu yazır.</summary>
    public const string OtherCode = "DIGER";

    private static readonly DocumentTypeEntry[] _all =
    {
        new("MUQAVILE",   "Əmək müqaviləsi",                 UsuallyExpires: true),
        new("EMR",        "İşə qəbul əmri",                  UsuallyExpires: false),
        new("SEXSIYYET",  "Şəxsiyyət vəsiqəsi",              UsuallyExpires: true),
        new("SAGLAMLIQ",  "Sağlamlıq kitabçası / tibbi arayış", UsuallyExpires: true),
        new("TEHSIL",     "Təhsil sənədi (diplom/attestat)", UsuallyExpires: false),
        new("SERTIFIKAT", "Sertifikat / ixtisas sənədi",     UsuallyExpires: true),
        new("MESULIYYET", "Maddi məsuliyyət müqaviləsi",     UsuallyExpires: false),
        new("HERBI",      "Hərbi bilet",                     UsuallyExpires: false),
        new("ARAYIS",     "Arayış",                          UsuallyExpires: true),
        new("SURUCULUK",  "Sürücülük vəsiqəsi",              UsuallyExpires: true),
    };

    /// <summary>Kataloqun tam siyahısı — ekranda göstərilən sıra ilə.</summary>
    public static IReadOnlyList<DocumentTypeEntry> All => _all;

    /// <summary>
    /// Verilmiş kodun kataloq sətrini qaytarır; kataloqda yoxdursa <c>null</c>.
    /// Müqayisə <see cref="EmployeeDocument"/>-in normallaşdırması ilə eynidir
    /// (trim + böyük hərf) — əks halda bazadakı sətir kataloqla üst-üstə düşməzdi.
    /// </summary>
    public static DocumentTypeEntry? TryDescribe(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var normalized = Normalize(code);
        return _all.FirstOrDefault(e => string.Equals(e.Code, normalized, StringComparison.Ordinal));
    }

    /// <summary>
    /// Ekran adı: kataloqdakı sətir üçün insan dilində ad, kataloqda olmayan (köhnə və ya
    /// «Digər» ilə daxil edilmiş) kod üçün KODUN ÖZÜ. Boş sətir QAYTARILMIR — sənəd sətri
    /// ekranda adsız görünsəydi istifadəçi onu heç cür ayırd edə bilməzdi.
    /// </summary>
    public static string Describe(string? code)
    {
        var entry = TryDescribe(code);
        if (entry is not null) return entry.Label;
        var normalized = Normalize(code ?? string.Empty);
        return normalized.Length == 0 ? "(növ göstərilməyib)" : normalized;
    }

    /// <summary><see cref="EmployeeDocument"/> ilə EYNİ normallaşdırma.</summary>
    public static string Normalize(string code)
        => (code ?? string.Empty).Trim().ToUpperInvariant();
}
