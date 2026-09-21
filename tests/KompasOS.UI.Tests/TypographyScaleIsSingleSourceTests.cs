using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// ŞRİFT ÖLÇÜSÜ YALNIZ TOKEN-DƏN — ekranda rəqəm yazılmır.
///
/// <para>
/// <b>Nə sınmışdı (ölçüldü, 2026-09-21).</b> XAML-də <b>135</b> hardcode şrift ölçüsü vardı
/// və onlar <b>17 fərqli dəyər</b> işlədirdi: 10, 11, 12, 13, 14, 15, 16, 18, 19, 20, 22,
/// 24, 26, 28, 30, 32, 36. Dizayn sistemində isə cəmi doqquz pillə var. Nəticə istifadəçinin
/// gördüyü şey oldu: «heç bir şey simmetrik deyil».
/// </para>
///
/// <para>
/// Ən aydın nümunə: <b>eyni tip rəqəm üç ölçüdə</b> idi və ikisi EYNİ EKRANDA görünürdü —
/// «Şəxsi kabinet»də xal balansı 36, cərimə cəmi 30; idarə panelində 32. Göz onları
/// müqayisə edir və fərqli ölçünü «bu daha vacibdir» kimi oxuyur, halbuki belə sıra yoxdur.
/// </para>
///
/// <para>
/// Miqyas indi <c>KompasTypography.xaml</c>-dadır və ONA görə dəyişir. Rəqəm yazmaq həmin
/// vahid mənbəni yan keçir — ona görə qadağandır.
/// </para>
/// </summary>
public class TypographyScaleIsSingleSourceTests
{
    private static readonly Regex HardcodedFontSize = new(
        @"FontSize\s*=\s*""(?<size>\d+(\.\d+)?)""", RegexOptions.Compiled);

    /// <summary>
    /// Miqyasın ÖZÜ burada təyin olunur — yeganə fayl ki, orada rəqəm yazılır.
    /// </summary>
    private const string ScaleFile = "KompasTypography.xaml";

    [Fact]
    public void No_view_hardcodes_a_font_size()
    {
        var offenders = new List<string>();

        foreach (var xaml in XamlFiles())
        {
            if (string.Equals(Path.GetFileName(xaml), ScaleFile, StringComparison.OrdinalIgnoreCase))
                continue;

            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));
            foreach (Match m in HardcodedFontSize.Matches(text))
                offenders.Add($"{Path.GetFileName(xaml)}:{LineOf(text, m.Index)} → FontSize=\"{m.Groups["size"].Value}\"");
        }

        Assert.True(offenders.Count == 0,
            "Şrift ölçüsü KODDA yazılıb — miqyas `KompasTypography.xaml`-dadır və token ilə "
            + "işlədilməlidir (`FontSize=\"{DynamicResource Font.Size.Md}\"`):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Miqyasın özü DARDIR — hər yeni ehtiyac üçün pillə əlavə etmək onu miqyas olmaqdan
    /// çıxarardı. Hədd səxavətlidir; məqsəd artımı GÖRÜNƏN etməkdir, qadağan etmək deyil.
    /// </summary>
    [Fact]
    public void The_scale_itself_stays_small()
    {
        var scale = XamlFiles().Single(f =>
            string.Equals(Path.GetFileName(f), ScaleFile, StringComparison.OrdinalIgnoreCase));

        var steps = Regex.Matches(
                File.ReadAllText(scale, Encoding.UTF8),
                @"x:Key=""Font\.Size\.[A-Za-z]+""")
            .Count;

        Assert.True(steps is > 0 and <= 16,
            $"Tipoqrafiya miqyasında {steps} pillə var. Miqyas darsa oxunur; genişlənəndə "
            + "o, sadəcə rəqəm siyahısına çevrilir.");
    }

    /// <summary>Skanın özü sınıb boş nəticə verməməlidir.</summary>
    [Fact]
    public void The_scan_actually_reads_the_views()
        => Assert.True(XamlFiles().Count >= 60,
            $"Yalnız {XamlFiles().Count} XAML tapıldı — axtarış sınmış ola bilər.");

    private static IReadOnlyList<string> XamlFiles()
    {
        var root = UiRoot();
        return new[] { "Views", "Controls", "Themes" }
            .Select(d => Path.Combine(root, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.xaml", SearchOption.AllDirectories))
            .ToList();
    }

    /// <summary>
    /// Şərhlər atılır: bu düzəlişin izahı XAML şərhlərində yazılıb və orada ölçü rəqəmləri
    /// hərfi keçir. Testin öz sənədini tapması qüsurdur, tapıntı deyil.
    /// </summary>
    private static string StripComments(string xaml) =>
        Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static int LineOf(string text, int index) => text.Take(index).Count(c => c == '\n') + 1;

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
