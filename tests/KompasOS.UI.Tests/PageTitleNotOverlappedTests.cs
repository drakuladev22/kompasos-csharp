using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Səhifə başlığı məzmun konteyneri ilə EYNİ <c>Grid.Row</c>-da olmamalıdır.
///
/// <para>
/// <b>Niyə bu test var:</b> bu səhv İKİ DƏFƏ edildi və hər ikisində eyni səbəbdən — filtr
/// kartının İÇİNDƏKİ sətirlər əl ilə sürüşdürülərkən kartın ÖZ <c>Grid.Row</c>-u da
/// təsadüfən dəyişdirildi. Nəticə hər iki dəfə eyni oldu: kart səhifə başlığının üstünə
/// düşdü və başlıq tamamilə görünməz qaldı.
/// </para>
///
/// <para>
/// <b>Niyə kompilyator və digər testlər tutmur:</b> <c>Grid.Row="0"</c> tamamilə düzgün
/// XAML-dır. İki element eyni xanada üst-üstə düşür — WPF bunu XƏTA saymır, sadəcə birini
/// digərinin üstünə çəkir. Səhv yalnız ekrana baxanda görünür.
/// </para>
///
/// <para>
/// <b>Yoxlama XML olaraq aparılır, mətn axtarışı ilə deyil.</b> İlk yazılışda sadəcə
/// «başlığın sətri = ilk kartın sətri» müqayisə edilirdi və test iki YANLIŞ siqnal verdi:
/// həmin kartlar iç-içə Grid-lərdə idi, yəni başlıqla heç vaxt toqquşmurdu. İndi yalnız
/// EYNİ Grid-in birbaşa qardaş elementləri müqayisə olunur.
/// </para>
///
/// <para>
/// <c>HelpButton</c> kimi üst-üstə düşən elementlər qəsdən istisna edilir — «?» düyməsi
/// başlıqla eyni sətirdə, sağ küncdə durur və bu, doğru davranışdır. Yalnız MƏZMUN
/// konteynerləri (kart, bento şəbəkəsi, scroll, cədvəl) toqquşma sayılır.
/// </para>
/// </summary>
public class PageTitleNotOverlappedTests
{
    /// <summary>Başlığın üstünü ÖRTƏ biləcək məzmun konteynerləri.</summary>
    private static readonly HashSet<string> ContentContainers = new(StringComparer.Ordinal)
    {
        "Card", "BentoGrid", "ScrollViewer", "DataGrid", "TabControl",
    };

    [Fact]
    public void No_page_title_shares_its_grid_row_with_a_sibling_content_container()
    {
        var offenders = new List<string>();

        foreach (var file in ViewFiles())
        {
            XDocument doc;
            try { doc = XDocument.Load(file); }
            catch (System.Xml.XmlException) { continue; } // XAML-ı XML kimi oxumaq mümkün olmadı

            foreach (var grid in doc.Descendants().Where(e => e.Name.LocalName == "Grid"))
            {
                var children = grid.Elements()
                    .Where(e => !e.Name.LocalName.Contains('.')) // `Grid.RowDefinitions` və s. deyil
                    .ToList();
                if (children.Count < 2) continue;

                var titleChild = children.FirstOrDefault(ContainsPageTitle);
                if (titleChild is null) continue;

                var titleRow = RowOf(titleChild);

                foreach (var sibling in children)
                {
                    if (ReferenceEquals(sibling, titleChild)) continue;
                    if (RowOf(sibling) != titleRow) continue;

                    // QƏSDƏN üst-üstə düşən elementlər istisnadır: `Grid.RowSpan` > 1 olan
                    // element bir neçə sətri BİLƏRƏKDƏN əhatə edir (modal örtük, tam-səhifə
                    // overlay). Onun başlıqla eyni sətirdə olması səhv deyil, məqsəddir —
                    // məsələn `DashboardBuilderView`-dakı `GlassModal` `RowSpan="99"` ilə
                    // bütün səhifəni örtür. Təsadüfi toqquşma isə HƏMİŞƏ tək sətirlidir.
                    if (SpansMultipleRows(sibling)) continue;

                    if (!IsContentContainer(sibling)) continue;

                    offenders.Add(
                        $"{Path.GetFileName(file)} → başlıq və «{sibling.Name.LocalName}» " +
                        $"hər ikisi Grid.Row=\"{titleRow}\"");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Səhifə başlığı məzmun konteyneri ilə eyni sətirdədir — konteyner başlığın üstünə "
            + "düşür və başlıq görünmür.\n  " + string.Join("\n  ", offenders));
    }

    private static bool ContainsPageTitle(XElement element) =>
        element.DescendantsAndSelf().Any(e =>
            (string?)e.Attribute("Style") is { } style && style.Contains("Text.PageTitle", StringComparison.Ordinal));

    /// <summary>Element özü konteynerdir, ya da birbaşa onu saxlayır (məs. Border → Card).</summary>
    private static bool IsContentContainer(XElement element) =>
        element.DescendantsAndSelf().Any(e => ContentContainers.Contains(e.Name.LocalName));

    /// <summary>Element bir neçə sətri qəsdən əhatə edirmi (<c>Grid.RowSpan</c> &gt; 1).</summary>
    private static bool SpansMultipleRows(XElement element)
    {
        var raw = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "Grid.RowSpan")?.Value;
        return int.TryParse(raw, out var span) && span > 1;
    }

    /// <summary>
    /// Elementin <c>Grid.Row</c>-u; təyin edilməyibsə WPF defoltu <c>0</c>-dır.
    ///
    /// <para>
    /// <b>Atributun adı «Row» DEYİL, «Grid.Row»-dur.</b> XAML-da qoşma xassə prefikssiz
    /// yazılır (<c>Grid.Row="1"</c>) və XLinq onu bütöv ad kimi oxuyur — yəni
    /// <c>LocalName == "Row"</c> yoxlaması HEÇ VAXT tutmur. İlk yazılışda məhz bu səhv
    /// vardı: hər elementə defolt <c>"0"</c> qayıdırdı və test bütün başlıqları bütün
    /// kartlarla «eyni sətirdə» sayıb yalan siqnal verirdi.
    /// </para>
    /// </summary>
    private static string RowOf(XElement element) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == "Grid.Row")?.Value ?? "0";

    private static IEnumerable<string> ViewFiles()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        var views = Path.Combine(dir!, "src", "KompasOS.UI", "Views");
        return Directory.EnumerateFiles(views, "*.xaml", SearchOption.AllDirectories);
    }
}
