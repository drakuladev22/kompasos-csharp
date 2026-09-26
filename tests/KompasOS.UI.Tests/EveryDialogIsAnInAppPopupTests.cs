using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// HƏR DİALOQ PROQRAMIN İÇİNDƏDİR — nativ Windows başlıq zolağı YOXDUR.
///
/// <para>
/// <b>Niyə bu test var.</b> Sahibin qaydası birdir və dəfələrlə təkrarlanıb: «proqram
/// içində popup, əlavə Windows ekranı yox». Qayda 16 dialoq pəncərəsinə aiddir və hər
/// faylda əl ilə tətbiq olunurdu — nəticədə hissə-hissə düzəldildi və hər dəfə bir neçəsi
/// qaldı. «1C server əlavə et» ekranı məhz belə, iki mərhələdən sonra da nativ çərçivə ilə
/// açılırdı və istifadəçi onu yenidən bildirməli oldu.
/// </para>
///
/// <para>
/// Bir-bir düzəltmək iş üsulu deyil: qayda BİR yerdə yoxlanılmalıdır. Yeni dialoq əlavə
/// edən şəxs bunu unutsa, test onu dərhal adı ilə göstərir.
/// </para>
///
/// <para>
/// <b>İstisnalar (<see cref="TopLevelWindows"/>)</b> — proqramın ƏSL pəncərələri.
/// Onlar dialoq deyil, tətbiqin özüdür və nativ çərçivə orada DOĞRUDUR: istifadəçi
/// onları Windows-un öz qaydaları ilə (Aero Snap, taskbar, minimize) idarə etməlidir.
/// </para>
/// </summary>
public class EveryDialogIsAnInAppPopupTests
{
    /// <summary>
    /// Dialoq OLMAYAN pəncərələr. Siyahı QISA qalmalıdır — hər ad bir istisnadır və
    /// səbəbi ilə yazılır.
    /// </summary>
    private static readonly HashSet<string> TopLevelWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        // Proqramın əsas pəncərəsi — Aero Snap, taskbar və minimize Windows-undur.
        "MainWindow.xaml",
        // Mağaza terminalı: özü tam-ekran qabıqdır, dialoq deyil.
        "KioskWindow.xaml",
        // Açılış ekranı — çərçivəsizdir, lakin `WindowStyle` yerinə öz qaydası var.
        "SplashWindow.xaml",
    };

    [Fact]
    public void No_dialog_window_uses_the_native_title_bar()
    {
        var offenders = new List<string>();
        var checkedCount = 0;

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(xaml);
            if (TopLevelWindows.Contains(name)) continue;

            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));
            if (!IsWindow(text)) continue;

            checkedCount++;
            if (!text.Contains("WindowStyle=\"None\"", StringComparison.Ordinal))
                offenders.Add($"{name} — `WindowStyle=\"None\"` yoxdur (nativ başlıq görünür).");
        }

        Assert.True(offenders.Count == 0,
            "Bu dialoqlar hələ də nativ Windows çərçivəsi ilə açılır — proqramın içində "
            + "popup olmalıdırlar:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));

        // DÖŞƏMƏ: axtarış sınıb sıfır fayl yoxlamamalıdır.
        Assert.True(checkedCount >= 10,
            $"Yalnız {checkedCount} dialoq tapıldı — axtarış sınmış ola bilər.");
    }

    /// <summary>
    /// Başlıqsız pəncərəni bağlamağın və tərpətməyin YOLU OLMALIDIR.
    ///
    /// <para>
    /// Nativ çərçivəni götürmək X düyməsini də götürür. Ortaq davranış
    /// (<c>InAppDialogChrome</c>) Esc və sürükləmə verir; bəzi köhnə dialoqlar isə eyni
    /// işi öz code-behind-ında görür (<c>OnPreviewKeyDown</c>). İkisindən BİRİ mütləqdir —
    /// əks halda istifadəçi dialoqda kilidlənir.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_chromeless_dialog_can_be_closed_without_a_title_bar()
    {
        var offenders = new List<string>();

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(xaml);
            if (TopLevelWindows.Contains(name)) continue;

            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));
            if (!IsWindow(text) || !text.Contains("WindowStyle=\"None\"", StringComparison.Ordinal)) continue;

            if (text.Contains("InAppDialogChrome.Enable=\"True\"", StringComparison.Ordinal)) continue;

            var codeBehind = xaml + ".cs";
            var hasOwnEscape = File.Exists(codeBehind)
                && File.ReadAllText(codeBehind, Encoding.UTF8)
                       .Contains("OnPreviewKeyDown", StringComparison.Ordinal);

            if (!hasOwnEscape)
                offenders.Add($"{name} — nə `InAppDialogChrome.Enable`, nə öz Esc işləyicisi var.");
        }

        Assert.True(offenders.Count == 0,
            "Çərçivəsiz dialoqu bağlamağın yolu yoxdur — istifadəçi orada kilidlənir:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// <c>AllowsTransparency="True"</c> QADAĞANDIR — WPF-də ClearType-ı TAMAMİLƏ söndürür
    /// (subpiksel əvəzinə boz antialias) və mətn «yayılmış» görünür. İstifadəçinin
    /// «hər şey piksel-pikseldir, net olsun» qeydinin ölçülmüş səbəbi məhz bu idi:
    /// 14 pəncərədən 14-ü şəffaf idi.
    /// </summary>
    /// <summary>
    /// Şəffaflığa İCAZƏ VERİLƏN yeganə pəncərə.
    ///
    /// <para>
    /// Açılış ekranı çərçivəsiz, yuvarlaq künclü bir kartdır və fonu <c>Transparent</c>-dir —
    /// şəffaflıq onun FORMASINI qurur, bəzək deyil. Mətni isə bir neçə söz, bir saniyəlikdir;
    /// ClearType itkisi burada ölçülə bilən zərər vermir. Qalan hər pəncərədə isə istifadəçi
    /// oxuyur və yazır, ona görə qayda sərtdir.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> TransparencyAllowed =
        new(StringComparer.OrdinalIgnoreCase) { "SplashWindow.xaml" };

    [Fact]
    public void No_window_turns_on_transparency()
    {
        // ŞƏRHLƏR ÇIXARILIR. Bu düzəlişin izahı XAML şərhlərində yazılıb və orada
        // atributun adı hərfi keçir — skan onları «pozuntu» kimi tutub 12 yalançı
        // siqnal verirdi. Testin öz sənədini tapması qüsurdur, tapıntı deyil.
        var offenders = Directory
            .EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !TransparencyAllowed.Contains(Path.GetFileName(f)))
            .Where(f => StripComments(File.ReadAllText(f, Encoding.UTF8))
                            .Contains("AllowsTransparency=\"True\"", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(offenders.Count == 0,
            "`AllowsTransparency=\"True\"` ClearType-ı söndürür — mətn yayğınlaşır: "
            + string.Join(", ", offenders));
    }

    /// <summary>
    /// DİALOQ «QUTUDAN-QUTUYA»DIR: pəncərənin özü kartdır, ətrafında heç nə daşmır.
    ///
    /// <para>
    /// <b>Qüsur (sahibin şikayəti, 2026-09-26):</b> «alert box-ların qırağındakı qara
    /// background box-ları yığışdır; bəzilərində kvadrat qalıb — oval-dırsa qıraqlar oval».
    /// Dialoq pəncərəsi opaqdır (yuxarıdakı şəffaflıq qadağası), ona görə kartın ətrafındakı
    /// hər «şəffaf» boşluq əslində tünd düzbucaqlı kimi görünürdü, kartın öz radiusu isə
    /// düzbucaqlı pəncərənin küncündə tünd kvadrat qoyurdu. Düzəliş bir-bir edilmişdi və
    /// hər dəfə bir neçə dialoq qalmışdı — qayda burada BİR yerdə yoxlanılır.
    /// </para>
    ///
    /// <para>
    /// Yoxlanan: (1) künc yuvarlaqlığını pəncərənin özü daşıyır
    /// (<c>RoundedDialogWindow.Enable</c>); (2) kök elementin <c>Margin</c>-i yoxdur;
    /// (3) kök və onun ilk uşağı öz <c>CornerRadius</c>/<c>Effect</c>-ini daşımır;
    /// (4) ayrıca kart fon qatı (<c>GlassPanel</c>, <c>Glass.Modal</c>) yoxdur — kartın fonu
    /// pəncərənin fonudur. Tam ekranı örtən kilid pəncərələri (<c>Maximized</c>) kənardadır:
    /// orada kart ekranın ortasındakı elementdir, pəncərə deyil.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_dialog_is_box_to_box_with_nothing_around_the_card()
    {
        var offenders = new List<string>();
        var checkedCount = 0;

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(xaml);
            if (TopLevelWindows.Contains(name)) continue;

            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));
            if (!IsWindow(text) || !text.Contains("WindowStyle=\"None\"", StringComparison.Ordinal)) continue;
            if (text.Contains("WindowState=\"Maximized\"", StringComparison.Ordinal)) continue;

            checkedCount++;
            if (!text.Contains("RoundedDialogWindow.Enable=\"True\"", StringComparison.Ordinal))
                offenders.Add($"{name} — `RoundedDialogWindow.Enable` yoxdur (pəncərə düzbucaqlı qalır).");

            if (text.Contains("Glass.Modal}", StringComparison.Ordinal))
                offenders.Add($"{name} — ayrıca kart fon qatı `Glass.Modal` (fon pəncərənin özü olmalıdır).");

            var root = System.Xml.Linq.XDocument.Parse(text).Root!;
            var content = ContentChildren(root).FirstOrDefault();
            if (content is null) continue;

            if (content.Attribute("Margin") is not null)
                offenders.Add($"{name} — kök `{content.Name.LocalName}` elementində Margin var (kartın ətrafında tünd zolaq).");

            // Kart fonu qatı = MƏZMUNSUZ GlassPanel (kartın arxasına qoyulan boş qardaş qat).
            // Məzmunlu GlassPanel isə bölmə kartıdır (məs. lisenziya panelindəki tab qrupu) —
            // pəncərə fonu deyil, qadağan deyil.
            var cardLevel = new[] { content }.Concat(ContentChildren(content).Take(1)).ToList();
            foreach (var el in cardLevel.Concat(cardLevel.SelectMany(ContentChildren)))
                if (el.Name.LocalName == "GlassPanel" && !ContentChildren(el).Any())
                    offenders.Add($"{name} — kart fonu ayrıca `GlassPanel` qatıdır (fon pəncərənin özü olmalıdır).");

            foreach (var el in cardLevel)
            {
                if (el.Attribute("CornerRadius") is not null)
                    offenders.Add($"{name} — `{el.Name.LocalName}` öz CornerRadius-unu daşıyır (küncdə fon kvadratı).");
                if (el.Attribute("Effect") is not null)
                    offenders.Add($"{name} — `{el.Name.LocalName}` kölgəsi pəncərə kənarında kəsilir.");
            }
        }

        Assert.True(offenders.Count == 0,
            "Dialoq kartın ətrafında pəncərə fonu göstərir:" + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));
        Assert.True(checkedCount >= 15, $"Yalnız {checkedCount} dialoq tapıldı — axtarış sınmış ola bilər.");
    }

    /// <summary>Xassə elementləri (<c>Window.Resources</c>, <c>Grid.RowDefinitions</c>) məzmun deyil.</summary>
    private static IEnumerable<System.Xml.Linq.XElement> ContentChildren(System.Xml.Linq.XElement parent) =>
        parent.Elements().Where(e => !e.Name.LocalName.Contains('.', StringComparison.Ordinal));

    /// <summary>
    /// XML şərhlərini atır. Skan qaydanı KODDA axtarmalıdır; qaydanın İZAHI şərhdədir və
    /// orada eyni sətirlər hərfi keçir.
    /// </summary>
    private static string StripComments(string xaml) =>
        System.Text.RegularExpressions.Regex.Replace(
            xaml, "<!--.*?-->", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline);

    private static bool IsWindow(string text) =>
        text.Contains("<Window ", StringComparison.Ordinal)
        || text.TrimStart().StartsWith("<Window", StringComparison.Ordinal);

    private static string ViewsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "Views");
    }
}
