using System;
using System.Linq;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SƏNƏD NÖVÜ KATALOQU — «sənəd növünü seçə bilmirəm».
///
/// <para>
/// <b>Nə sınmışdı:</b> «İşçi sənədləri» ekranı növü SƏRBƏST MƏTN kimi soruşurdu. Eyni
/// sənəd «MUQAVILE», «MÜQAVİLƏ», «muqavile» kimi üç fərqli növ olurdu; <c>DocType</c>
/// yaradılışdan sonra dəyişmədiyi üçün səhv düzəldilə də bilmirdi, uyğunluq hesabatı isə
/// növə görə qruplaşdırdığından YANLIŞ nəticə verirdi.
/// </para>
///
/// <para>
/// Kataloq dropdown-un mənbəyidir. Bu testlər onun İKİ zəmanətini qoruyur:
/// kodlar unikaldır və kataloqda olmayan KÖHNƏ sətirlər hələ də oxunur (kataloq
/// məhdudiyyət deyil — təklifdir).
/// </para>
/// </summary>
public class EmployeeDocumentTypeCatalogTests
{
    [Fact]
    public void The_catalog_is_not_empty()
        => Assert.NotEmpty(EmployeeDocumentTypeCatalog.All);

    /// <summary>
    /// Dublikat kod açılan siyahıda iki eyni sətir yaradar və istifadəçi hansını
    /// seçdiyini bilməzdi.
    /// </summary>
    [Fact]
    public void Every_code_appears_only_once()
    {
        var codes = EmployeeDocumentTypeCatalog.All.Select(e => e.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// «Digər» kataloqun ÜZVÜ deyil — o, siyahının sonuna əlavə edilən AYRICA yoldur.
    /// Kataloqda olsaydı, onu seçən istifadəçi «DIGER» adlı növ yaradardı.
    /// </summary>
    [Fact]
    public void The_other_escape_is_not_a_catalog_entry()
    {
        Assert.DoesNotContain(
            EmployeeDocumentTypeCatalog.All,
            e => string.Equals(e.Code, EmployeeDocumentTypeCatalog.OtherCode, StringComparison.Ordinal));
    }

    /// <summary>
    /// Kodlar bazaya yazıldığı formadadır: <see cref="EmployeeDocument"/> növü trim +
    /// böyük hərfə çevirir. Kataloq başqa formada saxlasaydı, yazılan sətir öz kataloq
    /// sətrini tapa bilməzdi və ekranda xam kod görünərdi.
    /// </summary>
    [Fact]
    public void Codes_are_already_in_the_normalized_form_the_entity_stores()
    {
        foreach (var entry in EmployeeDocumentTypeCatalog.All)
            Assert.Equal(entry.Code, EmployeeDocumentTypeCatalog.Normalize(entry.Code));
    }

    /// <summary>Kataloq kodu ekranda insan dilində ad kimi görünür.</summary>
    [Fact]
    public void A_known_code_is_described_with_its_label()
    {
        var first = EmployeeDocumentTypeCatalog.All[0];
        Assert.Equal(first.Label, EmployeeDocumentTypeCatalog.Describe(first.Code));
    }

    /// <summary>Kiçik hərflə gələn köhnə sətir də tanınır — müqayisə normallaşdırılıb.</summary>
    [Fact]
    public void Lookup_is_case_and_whitespace_insensitive()
    {
        var first = EmployeeDocumentTypeCatalog.All[0];
        Assert.Equal(first, EmployeeDocumentTypeCatalog.TryDescribe($"  {first.Code.ToLowerInvariant()} "));
    }

    /// <summary>
    /// <b>ƏSAS QAPI:</b> kataloqda OLMAYAN kod partlamır və itmir — kodun ÖZÜ göstərilir.
    /// Bu olmasa, kataloqdan əvvəl yaradılmış bütün sətirlər ekranda adsız qalardı.
    /// </summary>
    [Fact]
    public void An_unknown_legacy_code_is_shown_as_is()
    {
        Assert.Null(EmployeeDocumentTypeCatalog.TryDescribe("RAZILIQ_FORMASI"));
        Assert.Equal("RAZILIQ_FORMASI", EmployeeDocumentTypeCatalog.Describe("raziliq_formasi"));
    }

    /// <summary>Boş növ ekranda boş sətir kimi görünməməlidir.</summary>
    [Fact]
    public void An_empty_code_still_produces_readable_text()
    {
        Assert.Equal("(növ göstərilməyib)", EmployeeDocumentTypeCatalog.Describe(null));
        Assert.Equal("(növ göstərilməyib)", EmployeeDocumentTypeCatalog.Describe("   "));
    }

    /// <summary>
    /// Kataloq kodları <see cref="EmployeeDocument"/>-in minimum uzunluq qapısını keçir —
    /// əks halda dropdown-dan seçilən dəyər aqreqatda rədd edilərdi.
    /// </summary>
    [Fact]
    public void Every_code_satisfies_the_aggregate_minimum_length()
    {
        foreach (var entry in EmployeeDocumentTypeCatalog.All)
            Assert.True(entry.Code.Length >= EmployeeDocument.MinDocTypeLength, entry.Code);
    }
}
