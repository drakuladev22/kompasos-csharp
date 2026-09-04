using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasOS.UI.Tests;

/// <summary>
/// `&lt;Run Text="{Binding …}"/&gt;` binding-lərinin AÇIQ rejimə malik olmasını tələb edir.
///
/// <para>
/// <b>WPF TƏLƏSİ:</b> <c>Run.Text</c> asılılıq property-si
/// <c>FrameworkPropertyMetadataOptions.BindsTwoWayByDefault</c> ilə qeydiyyatdan keçib —
/// yəni rejim yazılmasa binding <b>TwoWay</b> olur. Yalnız-oxunan (get-only) property-yə
/// bağlananda WPF ekran açılan an atır:
/// </para>
/// <code>
/// XamlParseException: A TwoWay or OneWayToSource binding cannot work on the
/// read-only property 'TenantName' of type '…InboxRowViewModel'.
/// </code>
/// <para>
/// Bu, canlı yoxlamada <c>support-inbox</c> bölməsini tamamilə açılmaz etmişdi. Digər
/// 5 faylda daha 18 belə binding vardı — hamısı gizli çökmə idi, çünki səhv YALNIZ
/// həmin sətir render olunanda üzə çıxır (məs. siyahıda ilk element gələndə).
/// </para>
/// <para>
/// <c>TextBlock.Text</c> bu problemdən azaddır (o, TwoWay defolt DEYİL) — qayda
/// məhz <c>Run</c>-a aiddir.
/// </para>
/// </summary>
public class RunTextBindingModeTests
{
    private static readonly Regex RunTextBinding =
        new(@"<Run\s+Text\s*=\s*""\{Binding(?<body>[^}]*)\}""", RegexOptions.Compiled);

    [Fact]
    public void Every_Run_Text_Binding_Declares_An_Explicit_Mode()
    {
        var problems = new List<string>();

        foreach (var file in EnumerateXaml())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in RunTextBinding.Matches(text))
            {
                var body = m.Groups["body"].Value;
                if (body.Contains("Mode=", StringComparison.Ordinal)) continue;

                var lineNo = text.Take(m.Index).Count(c => c == '\n') + 1;
                problems.Add($"{Path.GetFileName(file)}:{lineNo} — <Run Text=\"{{Binding{body}}}\">");
            }
        }

        Assert.True(problems.Count == 0,
            "`Run.Text` binding-i defolt TwoWay-dir və yalnız-oxunan property-də " +
            "XamlParseException ilə BÜTÜN ekranı öldürür. `Mode=OneWay` əlavə edin:\n  " +
            string.Join("\n  ", problems));
    }

    [Fact]
    public void The_Scan_Actually_Finds_Run_Text_Bindings()
    {
        // Yol və ya regex səhv olsa yuxarıdakı test heç nə tapmayıb sükutla keçərdi.
        var found = EnumerateXaml().Sum(f => RunTextBinding.Matches(File.ReadAllText(f)).Count);
        Assert.True(found > 10, $"Yalnız {found} `<Run Text=\"{{Binding …}}\">` tapıldı — tarama şübhəlidir.");
    }

    private static IEnumerable<string> EnumerateXaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI")))
            dir = dir.Parent;

        if (dir is null) return Array.Empty<string>();
        return Directory.EnumerateFiles(
            Path.Combine(dir.FullName, "src", "KompasOS.UI"), "*.xaml", SearchOption.AllDirectories);
    }
}
