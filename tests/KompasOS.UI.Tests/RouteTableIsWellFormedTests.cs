using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — marşrut cədvəlində eyni ad İKİ DƏFƏ ola bilməz.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>break-glass</c> marşrutu (şərh bloku ilə birlikdə) iki dəfə
/// yazılmışdı. Heç bir xəta yaranmırdı, çünki <c>NavigationService.Register</c> lüğət
/// İNDEKSATORU işlədir — ikinci qeydiyyat birincini SÜKUTLA üstündən yazır. Nəticələr:
/// </para>
/// <list type="bullet">
///   <item>skrinşot aləti eyni ekranı iki dəfə render edirdi (vaxt itkisi, təkrar fayl yazma);</item>
///   <item><c>ProductionRoutePolicies.All</c> üzərində sayılan hər şey (menyu paritet testləri,
///         sənədləşmə) yanlış rəqəm verirdi;</item>
///   <item>ƏN TƏHLÜKƏLİSİ: iki sətrin SİYASƏTİ fərqli olsaydı, hansının qüvvədə qaldığı
///         faylda YUXARIDAN-AŞAĞI sıraya bağlı olardı — yəni icazə qapısı təsadüfən
///         zəiflədilə bilərdi və bunu heç nə göstərməzdi.</item>
/// </list>
///
/// <para>
/// <b>Niyə TEST:</b> təkrar sətir kopyala-yapışdır zamanı yaranır və nə compiler, nə də
/// runtime ondan şikayət etmir. Yalnız avtomatik yoxlama onu tutur.
/// </para>
/// </summary>
public class RouteTableIsWellFormedTests
{
    [Fact]
    public void Marşrut_adları_TƏKRARLANMIR()
    {
        var duplicates = ProductionRoutePolicies.All
            .GroupBy(r => r.Route, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} ({g.Count()} dəfə)")
            .ToList();

        Assert.True(duplicates.Count == 0,
            "ProductionRoutePolicies.All-da təkrar marşrut adı var — ikinci qeydiyyat "
            + "birincini sükutla üstündən yazır (NavigationService lüğət indeksatoru): "
            + string.Join(", ", duplicates));
    }

    /// <summary>
    /// Eyni ekran tipi iki fərqli ada bağlanmamalıdır.
    /// <para>
    /// <c>NavigateTo&lt;TView&gt;()</c> tipdən marşruta ÇEVİRİR və lüğətdə tapdığı BİRİNCİ
    /// uyğunluğu götürür (<c>NavigationService.NavigateTo&lt;TView&gt;</c>). İki ad olsaydı,
    /// hansı icazə siyasətinin işlədiyi lüğətin daxili sırasından asılı olardı — yəni
    /// qeyri-deterministik icazə qapısı.
    /// </para>
    /// </summary>
    [Fact]
    public void Eyni_ekran_tipi_İKİ_marşruta_bağlanmır()
    {
        var duplicates = ProductionRoutePolicies.All
            .GroupBy(r => r.ViewType)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Name} → {string.Join(" / ", g.Select(x => x.Route))}")
            .ToList();

        Assert.True(duplicates.Count == 0,
            "Eyni View tipi bir neçə marşruta bağlanıb — NavigateTo<TView>() hansını "
            + "seçəcəyi deterministik deyil: " + string.Join("; ", duplicates));
    }

    /// <summary>
    /// Marşrut adı URL-vari kiçik-hərf-defis formatındadır.
    /// <para>
    /// Ad XAML-də <c>CommandParameter="route"</c> kimi ƏL İLƏ yazılır; böyük hərf və ya
    /// boşluq qarışsa naviqasiya sükutla işləməz (<c>NavigateTo</c> tapmadığını loglayır,
    /// düymə isə sadəcə cavab vermir).
    /// </para>
    /// </summary>
    [Fact]
    public void Marşrut_adları_kiçik_hərf_və_defisdən_ibarətdir()
    {
        var bad = new List<string>();
        foreach (var r in ProductionRoutePolicies.All)
        {
            if (string.IsNullOrWhiteSpace(r.Route)) { bad.Add("<boş>"); continue; }
            foreach (var ch in r.Route)
            {
                if (!(char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '-'))
                {
                    bad.Add(r.Route);
                    break;
                }
            }
        }

        Assert.True(bad.Count == 0,
            "Marşrut adı yalnız kiçik latın hərfi, rəqəm və defisdən ibarət olmalıdır: "
            + string.Join(", ", bad));
    }
}
