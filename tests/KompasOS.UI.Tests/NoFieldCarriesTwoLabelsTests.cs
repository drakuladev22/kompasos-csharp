using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// BİR SAHƏ — BİR ETİKET. Xarici etiket və üzən ipucu YANAŞI ola bilməz.
///
/// <para>
/// <b>Nə sınmışdı (istifadəçi bildirdi, 2026-09-21).</b> «İşçi profili» ekranında
/// bildiriş e-poçtu sahəsinin HƏM xarici etiketi («Bildiriş e-poçtu»), HƏM də
/// MaterialDesign-ın <c>HintAssist.Hint</c>-i («ad@sirket.az») vardı.
/// </para>
///
/// <para>
/// <c>HintAssist.Hint</c> BOŞ xanada içəridə dayanır, xana DOLANDA isə yuxarı üzüb
/// çərçivənin üstünə oturur — yəni düz xarici etiketin yerinə. Nəticədə iki yazı
/// bir-birinin üstünə düşür. Qüsur yalnız sahə DOLU olanda görünür, ona görə boş formada
/// sınaqdan keçirəndə heç nə nəzərə çarpmır.
/// </para>
///
/// <para>
/// <b>Qrup başlığı istisnadır:</b> bir neçə sahədən İBARƏT bloku adlandıran etiket
/// təkrar deyil. Ona görə yalnız etiketlə xananın ARASINDA başqa element olmayan hallar
/// sayılır — yəni etiket birbaşa həmin sahəyə aiddir.
/// </para>
/// </summary>
public class NoFieldCarriesTwoLabelsTests
{
    private static readonly Regex SectionLabel = new(
        @"Style=""\{StaticResource Text\.(SectionLabel|CardTitle)\}""",
        RegexOptions.Compiled);

    private static readonly Regex HintedInput = new(
        @"<(?:TextBox|PasswordBox|ComboBox|DatePicker)[^>]*?HintAssist\.Hint=""(?<hint>[^""]+)""",
        RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void No_input_has_both_an_outer_label_and_a_floating_hint()
    {
        var offenders = new List<string>();

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var text = StripComments(File.ReadAllText(xaml, Encoding.UTF8));

            foreach (Match label in SectionLabel.Matches(text))
            {
                // Etiketdən NÖVBƏTİ etiketə qədərki sahə — «bu etiketin bölgəsi».
                var next = SectionLabel.Match(text, label.Index + label.Length);
                var end = next.Success ? next.Index : text.Length;
                var region = text[label.Index..end];

                var hinted = HintedInput.Matches(region);

                // BİR etiket + BİR ipuculu xana = eyni sahəyə İKİ ad. Xana dolanda ipucu
                // yuxarı üzüb etiketin üstünə oturur.
                //
                // BİR etiket + ÇOX xana = QRUP BAŞLIĞI. Bu, təkrar deyil: başlıq bloku
                // adlandırır, ipuculr isə ayrı-ayrı sahələri. Fərqi saymaq ilə ayırırıq,
                // çünki mətnin özündən «bu başlıqdır» deyə bilməyin yolu yoxdur.
                if (hinted.Count != 1) continue;

                offenders.Add(
                    $"{Path.GetFileName(xaml)}:{LineOf(text, label.Index)} → xarici etiket + "
                    + $"üzən ipucu «{hinted[0].Groups["hint"].Value}»");
            }
        }

        Assert.True(offenders.Count == 0,
            "Bir sahədə İKİ etiket var — xana dolanda ipucu yuxarı üzüb etiketin üstünə "
            + "oturur və yazılar bir-birinin üstünə düşür. Birini seçin: ya xarici etiket, "
            + "ya ipucu."
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>Skanın özü sınıb sıfır fayl oxumamalıdır.</summary>
    [Fact]
    public void The_scan_actually_reads_the_views()
        => Assert.True(
            Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories).Count() >= 60,
            "XAML tapılmadı — axtarış sınmış ola bilər.");

    private static string StripComments(string xaml) =>
        Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static int LineOf(string text, int index) => text.Take(index).Count(c => c == '\n') + 1;

    private static string ViewsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "Views");
    }
}
