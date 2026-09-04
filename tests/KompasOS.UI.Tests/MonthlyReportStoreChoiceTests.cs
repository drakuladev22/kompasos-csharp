using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Interfaces;
using KompasOS.UI.ViewModels.Reports;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Aylıq hesabatın MAĞAZA/BREND seçicisinin qaydaları.
///
/// <para>
/// <b>Niyə bu testlər var:</b> <c>kompasos.stores.brand</c> sxemdə <c>NOT NULL</c> olsa da
/// C#-da UZUN müddət YALNIZ yazılırdı — heç bir oxu yolu yox idi. Brend filtri əlavə olunanda
/// üç qayda meydana çıxdı və hər üçü sükutla pozula bilər (səhv istifadəçiyə xəta kimi yox,
/// «sətirləri az olan fayl» kimi görünərdi):
/// </para>
/// <list type="number">
///   <item>tək filiallı brend qrup YARATMAMALIDIR (seçicidə eyni sətrin təkrarı);</item>
///   <item>böyük/kiçik hərf fərqi eyni brendi İKİYƏ BÖLMƏMƏLİDİR;</item>
///   <item>brend qrupu YALNIZ görünən (scope-dan keçmiş) filiallardan yığılmalıdır.</item>
/// </list>
///
/// <para>
/// <c>BuildStoreChoices</c> məhz bunun üçün <c>public static</c>-dir — 10 asılılıqlı ViewModel
/// qurmadan qaydanın özü yoxlanılır.
/// </para>
/// </summary>
public class MonthlyReportStoreChoiceTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static StoreRecord Store(string name, string brand) => new(
        Id: Guid.NewGuid(),
        TenantId: Tenant,
        Code: name.Replace(" ", string.Empty).ToUpperInvariant(),
        Name: name,
        Brand: brand,
        Address: null,
        Timezone: "Asia/Baku",
        IsActive: true);

    /// <summary>
    /// İstifadəçinin əsl tələbi: «Enza» seçəndə BÜTÜN Enza filialları bir anda çıxmalıdır.
    /// </summary>
    [Fact]
    public void Brand_With_Several_Branches_Becomes_One_Group_Covering_All_Of_Them()
    {
        var enzaA = Store("Enza Home Gənclik", "Enza Home");
        var enzaB = Store("Enza Home Xətai", "Enza Home");
        var enzaC = Store("Enza Home Nərimanov", "Enza Home");
        var emba = Store("Embawood Mərkəz", "Embawood");
        var embaB = Store("Embawood Sumqayıt", "Embawood");

        var choices = MonthlyReportsViewModel.BuildStoreChoices(
            new[] { enzaA, emba, enzaB, embaB, enzaC }, includeAllStores: true);

        var enzaGroup = Assert.Single(choices.Where(c => c.Brand == "Enza Home"));
        Assert.Equal(
            new[] { enzaA.Id, enzaB.Id, enzaC.Id }.OrderBy(x => x),
            enzaGroup.StoreIds!.OrderBy(x => x));

        // Etiketdə filial sayı görünür — istifadəçi faylı açmadan ƏVVƏL nə çıxacağını bilməlidir.
        Assert.Contains("3 filial", enzaGroup.NameAz);
    }

    /// <summary>
    /// «Bütün mağazalar» <c>null</c> süzgəcdir — brend qrupu ilə qarışdırılmamalıdır.
    /// </summary>
    [Fact]
    public void AllStores_Choice_Carries_No_Filter()
    {
        var choices = MonthlyReportsViewModel.BuildStoreChoices(
            new[] { Store("A", "Marka"), Store("B", "Marka") }, includeAllStores: true);

        Assert.Null(choices[0].StoreIds);
        Assert.Null(choices[0].Brand);
    }

    /// <summary>
    /// Store Manager kimi tək mağaza scope-unda «Bütün mağazalar» sətri OLMAMALIDIR —
    /// əks halda o sətir seçiləndə süzgəc <c>null</c> olub bütün şirkəti çıxarardı.
    /// </summary>
    [Fact]
    public void Single_Store_Scope_Gets_No_AllStores_Row()
    {
        var only = Store("Tək Filial", "Marka");

        var choices = MonthlyReportsViewModel.BuildStoreChoices(new[] { only }, includeAllStores: false);

        Assert.All(choices, c => Assert.NotNull(c.StoreIds));
        Assert.Equal(only.Id, Assert.Single(choices).SingleStoreId);
    }

    /// <summary>
    /// Tək filialı olan brend üçün qrup sətri yaradılmır — həmin sətir mağaza sətrinin
    /// eyni nüsxəsi olardı.
    /// </summary>
    [Fact]
    public void Brand_With_One_Branch_Does_Not_Get_A_Group_Row()
    {
        var lonely = Store("Yeganə Filial", "Tək Brend");
        var pairA = Store("Cüt A", "Cüt Brend");
        var pairB = Store("Cüt B", "Cüt Brend");

        var choices = MonthlyReportsViewModel.BuildStoreChoices(
            new[] { lonely, pairA, pairB }, includeAllStores: false);

        Assert.DoesNotContain(choices, c => c.Brand == "Tək Brend");
        Assert.Single(choices.Where(c => c.Brand == "Cüt Brend"));

        // Tək filiallı brendin mağazası siyahıdan DÜŞMÜR — sadəcə qrupu yoxdur.
        Assert.Contains(choices, c => c.SingleStoreId == lonely.Id);
    }

    /// <summary>
    /// «Enza Home» və «ENZA HOME» EYNİ brenddir. Bölünsəydi vendor aylıq icmalı natamam
    /// çıxarar və bunu xəta kimi YOX, sadəcə az sətirli fayl kimi görərdi.
    /// </summary>
    [Fact]
    public void Brand_Names_Differing_Only_By_Case_Or_Spacing_Are_One_Group()
    {
        var a = Store("Filial 1", "Enza Home");
        var b = Store("Filial 2", "ENZA HOME");
        var c = Store("Filial 3", "  Enza Home  ");

        var choices = MonthlyReportsViewModel.BuildStoreChoices(
            new[] { a, b, c }, includeAllStores: false);

        var group = Assert.Single(choices.Where(x => x.Brand is not null));
        Assert.Equal(3, group.StoreIds!.Count);
        Assert.Contains("3 filial", group.NameAz);
    }

    /// <summary>
    /// Brend qrupu YALNIZ ötürülən (scope-dan keçmiş) filiallardan yığılır. Bu test
    /// çağıranın süzgəcini təqlid edir: görünməyən filial qrupa DÜŞMƏMƏLİDİR — əks halda
    /// Mağaza Meneceri «Enza Home — 12 filial» seçib görməli olmadığı 11 filialın
    /// maaş/cərimə datasını çıxarardı.
    /// </summary>
    [Fact]
    public void Group_Never_Contains_A_Store_That_Was_Filtered_Out()
    {
        var mine = Store("Mənim Filialım", "Enza Home");
        var hidden = Store("Başqa Filial", "Enza Home");

        // Çağıran tərəf (LoadStoresAsync) `hidden`-i StoreScope ilə kəsib — bura düşmür.
        var choices = MonthlyReportsViewModel.BuildStoreChoices(new[] { mine }, includeAllStores: false);

        Assert.DoesNotContain(choices, c => c.StoreIds is not null && c.StoreIds.Contains(hidden.Id));

        // Tək görünən filial qaldığı üçün brend qrupu da yaranmır.
        Assert.DoesNotContain(choices, c => c.Brand is not null);
    }

    /// <summary>
    /// BOŞ siyahı «hamısı» DEYİL. Bu, <see cref="IMonthlyReportFactsProvider"/>-in yazılı
    /// müqaviləsidir; pozulsa mağazasız seçim sükutla BÜTÜN şirkətin hesabatına çevrilərdi.
    /// </summary>
    [Fact]
    public void Store_Choice_Never_Produces_An_Empty_Filter_List()
    {
        var choices = MonthlyReportsViewModel.BuildStoreChoices(
            new[] { Store("A", "Marka"), Store("B", "Marka") }, includeAllStores: true);

        Assert.All(choices, c => Assert.True(
            c.StoreIds is null || c.StoreIds.Count > 0,
            $"«{c.NameAz}» boş süzgəc siyahısı daşıyır — bu, sorğuda boş nəticə verir."));
    }
}
