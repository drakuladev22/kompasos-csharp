using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Tests;

/// <summary>
/// BÜTÜN XAML fayllarındakı <c>PackIconKind</c> adlarını enum-a qarşı yoxlayır.
///
/// <para>
/// <b>NİYƏ LAZIMDIR:</b> yanlış ikon adı KOMPİLYASİYA XƏTASI VERMİR — XAML-də sadəcə
/// sətirdir və yalnız ekran AÇILARKƏN <c>XamlParseException</c>-a çevrilir:
/// </para>
/// <code>
/// System.FormatException: WebhookOutline is not a valid value for PackIconKind.
/// </code>
/// <para>
/// Nəticə: bütün ekran ölür. Canlı yoxlamada (<c>--capture-screens</c>) məhz bu səbəbdən
/// üç bölmə açılmırdı: <c>webhooks</c> («WebhookOutline»), <c>audit</c> («HistoryOutline»),
/// <c>support-inbox</c> («Reopen»). Əvvəllər eyni sinifdən «DialpadOutline» də olub.
/// </para>
/// <para>
/// Bu test hər XAML faylını taradığı üçün GƏLƏCƏKDƏ əlavə ediləcək yanlış ad da dərhal
/// tutulur — ekranı əl ilə açmağa ehtiyac qalmır.
/// </para>
/// </summary>
public class XamlIconKindValidityTests
{
    /// <summary>
    /// `PackIconKind` tipli XAML atributları. Layihədə ÜÇ ayrı ad işlədilir və hər üçü
    /// eyni enum-a bağlanır (kodda təsdiqlənib):
    /// <list type="bullet">
    /// <item><c>materialDesign:PackIcon Kind="…"</c></item>
    /// <item><c>shared:EmptyState IconKind="…"</c> (<c>EmptyState.xaml.cs</c>)</item>
    /// <item><c>BentoCard Icon="…"</c> (<c>BentoGrid/BentoCard.cs</c>, nullable)</item>
    /// </list>
    /// Yalnız hərfi dəyərlər tutulur; <c>{Binding …}</c> kimi ifadələr avtomatik atılır,
    /// çünki mötərizə regex-ə uyğun gəlmir.
    /// </summary>
    private static readonly Regex KindAttribute =
        new(@"(?<attr>IconKind|Icon|Kind)\s*=\s*""(?<kind>[A-Za-z][A-Za-z0-9_]*)""", RegexOptions.Compiled);

    /// <summary>
    /// <c>Kind</c> və <c>Icon</c> adları BAŞQA kontrollarda da işlədilir və orada dəyər
    /// PackIconKind DEYİL (məs. <c>haulix:StatusBadge Kind="Aktiv"</c>). Ona görə bu iki
    /// ümumi ad yalnız sətir müvafiq kontrolu göstərəndə sayılır. <c>IconKind</c> isə
    /// yalnız <c>EmptyState</c>-də var, ona görə şərtsiz yoxlanılır — məhz bu səbəbdən
    /// <c>audit</c> ekranındakı «HistoryOutline» əvvəlki, dar taramada GÖRÜNMƏMİŞDİ.
    /// </summary>
    private static bool IsIconAttribute(string attr, string line) => attr switch
    {
        "IconKind" => true,
        "Kind" => line.Contains("PackIcon", StringComparison.Ordinal),
        "Icon" => line.Contains("BentoCard", StringComparison.Ordinal),
        _ => false,
    };

    [Fact]
    public void Every_PackIconKind_Used_In_Xaml_Exists_In_The_Enum()
    {
        var valid = new HashSet<string>(Enum.GetNames<PackIconKind>(), StringComparer.Ordinal);
        var problems = new List<string>();

        foreach (var file in EnumerateXaml())
        {
            var text = File.ReadAllText(file);
            var lineStarts = BuildLineIndex(text);

            foreach (Match m in KindAttribute.Matches(text))
            {
                var kind = m.Groups["kind"].Value;
                if (valid.Contains(kind)) continue;

                var lineNo = LineOf(lineStarts, m.Index);
                var line = LineText(text, lineStarts, lineNo);
                if (!IsIconAttribute(m.Groups["attr"].Value, line)) continue;

                var suggestion = Closest(valid, kind);
                problems.Add(
                    $"{Path.GetFileName(file)}:{lineNo} — «{kind}» PackIconKind-də YOXDUR." +
                    (suggestion is null ? string.Empty : $" Ola bilsin: {suggestion}"));
            }
        }

        Assert.True(problems.Count == 0,
            "Yanlış PackIconKind adı XamlParseException ilə BÜTÜN ekranı öldürür:\n  " +
            string.Join("\n  ", problems));
    }

    [Fact]
    public void The_Scan_Actually_Finds_Xaml_Files()
    {
        // Yol səhv olsa yuxarıdakı test heç nə tapmayıb SÜKUTLA keçərdi — bu, testi
        // faydasız edərdi. Ona görə tarama sahəsinin dolu olduğu ayrıca yoxlanılır.
        Assert.True(EnumerateXaml().Count() > 20);
    }

    // ─────────────── köməkçilər ───────────────

    private static IEnumerable<string> EnumerateXaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI")))
            dir = dir.Parent;

        if (dir is null) return Array.Empty<string>();
        return Directory.EnumerateFiles(
            Path.Combine(dir.FullName, "src", "KompasOS.UI"), "*.xaml", SearchOption.AllDirectories);
    }

    private static int[] BuildLineIndex(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
            if (text[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    private static int LineOf(int[] starts, int index)
    {
        var lo = Array.BinarySearch(starts, index);
        return lo >= 0 ? lo + 1 : ~lo;
    }

    private static string LineText(string text, int[] starts, int lineNo)
    {
        var start = starts[lineNo - 1];
        var end = lineNo < starts.Length ? starts[lineNo] : text.Length;
        return text[start..end];
    }

    /// <summary>Ən yaxın adı təklif edir — «Outline» şəkilçisi ən tez-tez rast gəlinən səhvdir.</summary>
    private static string? Closest(HashSet<string> valid, string kind)
    {
        if (kind.EndsWith("Outline", StringComparison.Ordinal))
        {
            var trimmed = kind[..^"Outline".Length];
            if (valid.Contains(trimmed)) return trimmed;
        }

        var candidates = valid
            .Where(v => v.StartsWith(kind, StringComparison.OrdinalIgnoreCase)
                        || kind.StartsWith(v, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => Math.Abs(v.Length - kind.Length))
            .Take(3)
            .ToList();

        return candidates.Count == 0 ? null : string.Join(" / ", candidates);
    }
}
