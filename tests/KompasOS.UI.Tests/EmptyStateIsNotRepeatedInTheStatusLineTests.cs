using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// BOŞ-HAL MESAJI İKİ YERDƏ TƏKRARLANMIR.
///
/// <para>
/// <b>Nə sınmışdı (skrinşot auditində tapıldı, 2026-09-21).</b> «Gəliş Təsdiq Növbəsi»
/// ekranı boş olanda eyni cümləni İKİ dəfə yazırdı: başlığın altında status sətri kimi
/// («Təsdiq gözləyən gəliş yoxdur.») və ekranın ortasında <c>EmptyState</c> bloku kimi
/// (eyni cümlə + ikon + izah).
/// </para>
///
/// <para>
/// Bu, xəta vermir və ekran «işləyir» — lakin istifadəçi eyni mətni iki yerdə görəndə
/// onların FƏRQLİ şeylər olub-olmadığını axtarmağa başlayır. Status sətrinin işi
/// <c>EmptyState</c>-in DEMƏDİYİNİ demәkdir (məsələn say: «7 işçi təsdiq gözləyir»).
/// </para>
///
/// <para>
/// <b>Niyə qapı:</b> naxış ucuzdur və təkrarlanır — hər yeni növbə ekranı eyni iki
/// elementi götürür. Bir dəfə düzəltmək kifayət etmir.
/// </para>
/// </summary>
public class EmptyStateIsNotRepeatedInTheStatusLineTests
{
    [Fact]
    public void No_screen_says_the_same_sentence_in_the_status_line_and_the_empty_state()
    {
        var views = EmptyStateTexts();
        Assert.True(views.Count >= 5,
            $"Yalnız {views.Count} `EmptyState` tapıldı — skan sınmış ola bilər.");

        var offenders = new List<string>();

        foreach (var (view, texts) in views)
        {
            // «FooView» → «FooViewModel» ilə başlayan model faylları.
            var prefix = view.Replace("View", string.Empty, StringComparison.Ordinal);

            foreach (var (model, literals) in StatusLiterals())
            {
                if (!model.StartsWith(prefix, StringComparison.Ordinal)) continue;

                foreach (var shared in texts.Select(Normalize)
                                            .Intersect(literals.Select(Normalize)))
                {
                    offenders.Add($"{view} ↔ {model}: «{shared}»");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Eyni cümlə həm status sətrində, həm boş-hal blokunda yazılır — ekranda "
            + "təkrar görünür. Status sətri boş halda SUSMALIDIR (mesajı `EmptyState` deyir):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));
    }

    /// <summary>Nöqtə, artıq boşluq və hərf böyüklüyü fərq etmir — göz onları eyni oxuyur.</summary>
    private static string Normalize(string text) =>
        Regex.Replace(text.Trim().TrimEnd('.').Trim(), @"\s+", " ").ToLowerInvariant();

    private static Dictionary<string, List<string>> EmptyStateTexts()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var xaml in Directory.EnumerateFiles(
                     Path.Combine(UiRoot(), "Views"), "*.xaml", SearchOption.AllDirectories))
        {
            var text = Regex.Replace(
                File.ReadAllText(xaml, Encoding.UTF8), "<!--.*?-->", string.Empty, RegexOptions.Singleline);

            var texts = new List<string>();
            foreach (Match block in Regex.Matches(text, @"<shared:EmptyState\b(.*?)/>", RegexOptions.Singleline))
                foreach (Match attr in Regex.Matches(block.Groups[1].Value, @"(?:Title|Message)=""([^""{}]+)"""))
                    texts.Add(attr.Groups[1].Value);

            if (texts.Count > 0) result[Path.GetFileNameWithoutExtension(xaml)] = texts;
        }

        return result;
    }

    private static Dictionary<string, List<string>> StatusLiterals()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(UiRoot(), "ViewModels"), "*.cs", SearchOption.AllDirectories))
        {
            var text = Regex.Replace(File.ReadAllText(file, Encoding.UTF8), @"//[^\n]*", string.Empty);

            var literals = Regex
                .Matches(text, @"StatusMessage\s*=\s*[^;]*?""([^""]{6,})""", RegexOptions.Singleline)
                .Select(m => m.Groups[1].Value)
                .ToList();

            if (literals.Count > 0) result[Path.GetFileNameWithoutExtension(file)] = literals;
        }

        return result;
    }

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
