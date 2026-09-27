using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — element öz <c>Style</c>-ının TRIGGER-inin dəyişdirdiyi xassəni atribut
/// kimi (yerli dəyər) YAZMIR.
///
/// <para>
/// <b>Nə sınmışdı (canlı QA, 2026-09-27):</b> filial söhbətinin mesaj qabarcığında
/// <c>HorizontalAlignment="Left"</c> və <c>Background</c> elementin öz atributunda idi,
/// <c>IsMine</c> / <c>PaletteIndex</c> trigger-ləri isə eyni xassələri Style-da dəyişirdi.
/// WPF-də yerli dəyər Style trigger-indən GÜCLÜDÜR — trigger heç bir xəta vermədən işləmirdi:
/// öz mesajı heç vaxt sağa keçmirdi, filial rəngi heç vaxt tətbiq olunmurdu. Build yaşıl,
/// testlər yaşıl idi; qüsur yalnız ekranda göründü.
/// </para>
///
/// <para>
/// <b>Qayda:</b> defolt dəyər <c>&lt;Setter&gt;</c>-də yazılır, trigger onu əvəz edir.
/// Yoxlama <c>&lt;X ...&gt;&lt;X.Style&gt;…&lt;Style.Triggers&gt;</c> formasına baxır —
/// xarici <c>StaticResource</c> stillərini deyil (onların trigger-ləri başqa fayldadır).
/// </para>
/// </summary>
public class LocalValueDoesNotShadowStyleTriggerTests
{
    private static readonly Regex ElementWithInlineStyle = new(
        @"<(?<tag>[\w:]+)\b(?<attrs>[^<>]*?)>\s*<\k<tag>\.Style>(?<style>.*?)</\k<tag>\.Style>",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TriggerSetter = new(@"<Setter\s+Property=""(?<prop>[\w.]+)""", RegexOptions.Compiled);

    [Fact]
    public void No_element_sets_locally_a_property_its_own_style_trigger_changes()
    {
        var problems = new List<string>();
        var checkedStyles = 0;

        foreach (var xaml in Directory.EnumerateFiles(UiSourceRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            if (xaml.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                xaml.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;

            var text = File.ReadAllText(xaml, Encoding.UTF8);
            foreach (Match m in ElementWithInlineStyle.Matches(text))
            {
                var parts = m.Groups["style"].Value.Split("<Style.Triggers>", 2, StringSplitOptions.None);
                if (parts.Length < 2) continue;
                checkedStyles++;

                var attrs = m.Groups["attrs"].Value;
                foreach (var prop in TriggerSetter.Matches(parts[1]).Select(s => s.Groups["prop"].Value).Distinct())
                {
                    if (Regex.IsMatch(attrs, @"(?<![\w.:])" + Regex.Escape(prop) + @"\s*="))
                    {
                        var line = text[..m.Index].Count(c => c == '\n') + 1;
                        problems.Add($"{Path.GetFileName(xaml)}:{line} <{m.Groups["tag"].Value}> {prop}");
                    }
                }
            }
        }

        // Axtarış sınıb heç nə yoxlamasaydı test sükutla yaşıl qalardı.
        Assert.True(checkedStyles >= 10, $"Yalnız {checkedStyles} trigger-li daxili stil tapıldı — axtarış sınıb?");
        Assert.True(problems.Count == 0,
            "Yerli atribut öz Style trigger-ini sükutla söndürür — defoltu <Setter>-ə köçürün:" +
            Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    private static string UiSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
