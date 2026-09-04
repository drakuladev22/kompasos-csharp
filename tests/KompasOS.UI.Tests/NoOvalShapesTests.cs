using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «PROQRAMDA OVAL HEÇ NƏ GÖRMƏYİM» — istifadəçinin birbaşa tələbi, kod ilə kilidlənir.
///
/// <para>
/// <b>Niyə test lazım oldu:</b> tələb bir dəfə deyiləndən sonra <c>Ellipse</c>-lər
/// <c>Rectangle</c>-a çevrildi, radiuslar kiçildildi — və oval YENƏ göründü, çünki iki
/// mənbə nəzərdən qaçmışdı:
/// </para>
/// <list type="number">
///   <item><c>MaterialDesignIconButton</c> / <c>MaterialDesignToolButton</c> — MaterialDesign-in
///     DAİRƏVİ ikon düymələri: məzmunu ellipsə kəsir və BASILANDA dairəvi ripple göstərir.
///     Statik ekran şəklində görünmür — yalnız istifadəçi düyməyə basanda üzə çıxır.</item>
///   <item>«tam yuvarlaq» radiuslar (<c>CornerRadius="999"</c>, ya da hündürlüyün yarısı) —
///     həb (pill) forması.</item>
/// </list>
///
/// <para>
/// Ona görə yoxlama GÖZLƏ deyil, MƏTNLƏ aparılır: hər <c>.xaml</c> faylı skan olunur.
/// Yeni ekran yazan hər kəs (insan və ya agent) bu qaydanı avtomatik alır.
/// </para>
/// </summary>
public class NoOvalShapesTests
{
    /// <summary>
    /// Dairəvi forma/ripple gətirən MaterialDesign stilləri. Yerinə
    /// <c>Button.Icon.Square</c> işlədilməlidir (<c>Themes/KompasButtons.xaml</c>).
    /// </summary>
    private static readonly string[] ForbiddenStyles =
    {
        "MaterialDesignIconButton",
        "MaterialDesignToolButton",
        "MaterialDesignFloatingActionButton",
        "MaterialDesignFloatingActionMiniButton",
    };

    private static IEnumerable<string> XamlFiles()
    {
        var root = RepoRoot();
        var ui = Path.Combine(root, "src", "KompasOS.UI");
        return Directory.EnumerateFiles(ui, "*.xaml", SearchOption.AllDirectories)
            // `obj/` altındakı generasiya olunmuş nüsxələr mənbə deyil.
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    [Fact]
    public void No_Xaml_Uses_A_Circular_MaterialDesign_Icon_Button()
    {
        var offenders = new List<string>();

        foreach (var file in XamlFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var style in ForbiddenStyles)
            {
                // Yalnız STİL İSTİNADI axtarılır (`Style="{... StyleName}"`), şərh mətni yox —
                // `KompasButtons.xaml`-dakı izah şərhində həmin ad qəsdən keçir.
                var pattern = $@"Style\s*=\s*""\{{\s*(?:Static|Dynamic)Resource\s+{Regex.Escape(style)}\s*\}}""";
                foreach (Match m in Regex.Matches(text, pattern))
                {
                    var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                    offenders.Add($"{Path.GetFileName(file)}:{line} → {style}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Dairəvi MaterialDesign ikon düyməsi işlədilib — basılanda OVAL ripple verir. " +
            "Yerinə `Button.Icon.Square` işlət.\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void No_Xaml_Declares_An_Ellipse()
    {
        var offenders = new List<string>();

        foreach (var file in XamlFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"<\s*Ellipse[\s/>]"))
            {
                var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line}");
            }
        }

        Assert.True(offenders.Count == 0,
            "`<Ellipse>` işlədilib. Yerinə `<Rectangle RadiusX=… RadiusY=…>` işlət.\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// «Həb» (pill) radiusu: 999 kimi qəsdən böyük dəyər, ya da praktikada tam yuvarlaq
    /// görünən ≥ 24. Kart/panel künclərinin 20–24 radiusu buraya DÜŞMÜR, çünki onlar
    /// böyük səthlərdir — qadağa kiçik elementlərə (düymə, nişan, badge) aiddir.
    /// Ona görə hədd yalnız açıq şəkildə «yuvarlaq etmək üçün» yazılan 100+ dəyərlərdir.
    /// </summary>
    [Fact]
    public void No_Xaml_Uses_A_Pill_Radius()
    {
        var offenders = new List<string>();

        foreach (var file in XamlFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"(?:CornerRadius|RadiusX|RadiusY)\s*=\s*""(\d{3,})"))
            {
                var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line} → {m.Groups[1].Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Həb (pill) radiusu işlədilib — bu, oval forma verir.\n  " + string.Join("\n  ", offenders));
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);

        Assert.NotNull(dir);
        return dir!;
    }
}
