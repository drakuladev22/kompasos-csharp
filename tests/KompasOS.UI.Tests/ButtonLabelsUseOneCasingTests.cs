using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// DÜYMƏ MƏTNLƏRİ BİR FORMADADIR — cümlə forması, BÖYÜK HƏRF YOX.
///
/// <para>
/// <b>Nə sınmışdı (ölçüldü, 2026-09-21).</b> Proqramda <b>75</b> düymə tam böyük hərflə,
/// <b>239</b>-u isə cümlə forması ilə yazılmışdı. Altı ekranda hər iki forma YANAŞI
/// görünürdü — məsələn növbə matrisində «İŞ GÜNÜ» və «Planı sil» eyni zolaqda.
/// İstifadəçi bunu «simmetrik deyil» kimi görür və haqlıdır: eyni səviyyəli iki əmr
/// fərqli yazılışda olanda göz onları fərqli çəkidə oxuyur.
/// </para>
///
/// <para>
/// <b>Niyə cümlə forması seçildi:</b> (a) çoxluq onsuz da odur — 239-a qarşı 75;
/// (b) böyük hərf uzun Azərbaycan sözlərini («DƏYİŞİKLİKLƏRİ YADDA SAXLA») oxunmaz
/// edir; (c) tam böyük hərf müasir interfeyslərdə «qışqıran» etiket sayılır.
/// </para>
///
/// <para>
/// Çevirmə MEXANİKİ APARILMADI: Azərbaycan əlifbasında <c>I → ı</c>, <c>İ → i</c>-dir və
/// <c>.ToLower()</c> bunu bilmir. Üstəlik skan iki ORFOQRAFİYA səhvi tapdı —
/// «AKTIVLƏŞDIR» və «DEAKTIVLƏŞDIR» <c>İ</c> yerinə <c>I</c> işlədirdi; böyük hərfdə
/// görünmürdü, kiçildiləndə «Aktıvləşdır» olacaqdı.
/// </para>
/// </summary>
public class ButtonLabelsUseOneCasingTests
{
    /// <summary>
    /// Tam böyük hərflə QALMASINA icazə verilən mətnlər — abreviaturalar və kodlar.
    /// Siyahı QISA qalmalıdır.
    /// </summary>
    private static readonly HashSet<string> AllowedUpper = new(StringComparer.Ordinal)
    {
        "PIN", "1C", "ERP", "POS", "HR", "SQL", "DB", "CSV", "PDF", "QR", "API", "NTP", "SMTP",
    };

    private static readonly Regex ButtonContent = new(
        @"<Button[^>]*?Content=""(?<text>[^""{}]+)""", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex ButtonBlock = new(
        @"<Button\b.*?</Button>", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex InnerText = new(
        @"<TextBlock[^>]*Text=""(?<text>[^""{}]+)""", RegexOptions.Compiled);

    [Fact]
    public void No_button_label_is_written_in_all_caps()
    {
        var offenders = new List<string>();
        var checkedCount = 0;

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));

            foreach (var label in LabelsIn(text))
            {
                checkedCount++;
                if (!IsAllCaps(label)) continue;
                if (AllowedUpper.Contains(label.Trim())) continue;

                offenders.Add($"{Path.GetFileName(xaml)} → «{label.Trim()}»");
            }
        }

        Assert.True(offenders.Count == 0,
            "Düymə mətni tam böyük hərflədir — proqramda forma BİRDİR (cümlə forması):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));

        // DÖŞƏMƏ: skan sınıb sıfır etiket yoxlamamalıdır.
        Assert.True(checkedCount >= 150,
            $"Yalnız {checkedCount} düymə etiketi tapıldı — axtarış sınmış ola bilər.");
    }

    /// <summary>
    /// Azərbaycan dilində <c>I</c> və <c>İ</c> AYRI hərflərdir. Sözün içində latın
    /// <c>I</c>-sı demək olar həmişə səhvdir: «aktivləşdir» sözündə <c>İ</c> olmalıdır.
    /// İki belə səhv məhz bu düzəliş zamanı tapıldı.
    /// </summary>
    [Fact]
    public void No_label_uses_a_dotless_capital_I_inside_a_word()
    {
        var offenders = new List<string>();

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));

            foreach (var label in LabelsIn(text))
            {
                // Sözün ORTASINDA və ya SONUNDA böyük `I` — yəni kiçik hərflərlə əhatələnmiş.
                if (Regex.IsMatch(label, "[a-zəöüçşğı]I|I[a-zəöüçşğı]"))
                    offenders.Add($"{Path.GetFileName(xaml)} → «{label.Trim()}»");
            }
        }

        Assert.True(offenders.Count == 0,
            "Sözün içində nöqtəsiz böyük `I` var — Azərbaycan dilində orada `İ` olmalıdır:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));
    }

    private static IEnumerable<string> LabelsIn(string xaml)
    {
        foreach (Match m in ButtonContent.Matches(xaml))
            yield return m.Groups["text"].Value;

        foreach (Match b in ButtonBlock.Matches(xaml))
            foreach (Match t in InnerText.Matches(b.Value))
                yield return t.Groups["text"].Value;
    }

    /// <summary>
    /// Hərflərin HAMISI böyükdürsə. Rəqəm və durğu işarəsi nəzərə alınmır — «30 GÜN UZAT»
    /// da böyük hərf sayılmalıdır.
    /// </summary>
    private static bool IsAllCaps(string label)
    {
        var letters = label.Where(char.IsLetter).ToList();
        return letters.Count > 1 && letters.All(char.IsUpper);
    }

    private static string StripComments(string xaml) =>
        Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static string ViewsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "Views");
    }
}
