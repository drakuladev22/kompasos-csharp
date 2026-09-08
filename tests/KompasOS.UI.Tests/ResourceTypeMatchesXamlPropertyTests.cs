using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — XAML xassəsinə verilən resurs açarı DOĞRU TİPDƏDİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> yeni dialoqda <c>CornerRadius="{StaticResource Radius.Modal.Value}"</c>
/// yazılmışdı. Həmin açar <c>system:Double</c>-dır (<c>24</c>), <c>CornerRadius</c> isə ayrı
/// tipdir — WPF parse anında <c>XamlParseException</c> atırdı: «'24' is not a valid value for
/// property 'CornerRadius'». Yəni HƏR xəta dialoqu çökərdi. Build yaşıl idi, çünki XAML
/// resurs açarlarının tipi kompilyasiyada YOXLANILMIR.
/// </para>
///
/// <para>
/// <b>Niyə bu qüsur asanlıqla təkrarlanır:</b> mövzu faylı EYNİ ölçünü İKİ tipdə saxlayır —
/// <c>Radius.Modal</c> (<c>CornerRadius</c>) və <c>Radius.Modal.Value</c> (<c>double</c>).
/// Bu, qəsdəndir: <c>Border.CornerRadius</c> birincisini, <c>Card.UniformCornerRadius</c>
/// isə ikincisini tələb edir. Adlar bir hərflə fərqləndiyi üçün səhv seçim təbiidir.
/// </para>
///
/// <para>
/// <b>Niyə pəncərə quran test DEYİL:</b> ilk variant dialoqu real <c>Window</c> kimi qurub
/// render edirdi. O, qüsuru tapdı, LAKİN test-prosesində WPF mühitini zəhərlədi və 12 başqa
/// UI testi sındı. Mətn skanı eyni qüsuru tutur, üstəlik BÜTÜN XAML fayllarında — yalnız
/// dialoqda yox.
/// </para>
/// </summary>
public class ResourceTypeMatchesXamlPropertyTests
{
    /// <summary>
    /// Xassə → resursun olmalı olduğu XAML tipi. Siyahı DARDIR: yalnız mövzu fayllarında
    /// həqiqətən elan olunmuş tiplər. Geniş siyahı yalançı xəbərdarlıq verərdi.
    /// </summary>
    private static readonly Dictionary<string, string[]> ExpectedTypes = new(StringComparer.Ordinal)
    {
        ["CornerRadius"] = new[] { "CornerRadius" },
        ["UniformCornerRadius"] = new[] { "system:Double", "sys:Double" },
        ["Margin"] = new[] { "Thickness" },
        ["Padding"] = new[] { "Thickness" },
        ["BorderThickness"] = new[] { "Thickness" },
    };

    /// <summary>
    /// Yoxlanan istifadə sayının aşağı həddi — skan sınıb sıfır tapsaydı test sükutla
    /// mənasızlaşardı (ən təhlükəli yalançı təhlükəsizlik).
    /// </summary>
    private const int MinimumUsagesChecked = 40;

    [Fact]
    public void Resurs_açarının_tipi_XAML_xassəsinə_uyğundur()
    {
        var declared = CollectDeclaredResources();
        var offenders = new List<string>();
        var checkedUsages = 0;

        foreach (var file in Directory.EnumerateFiles(UiRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            if (IsGenerated(file)) continue;

            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file, Encoding.UTF8);

            foreach (Match m in Regex.Matches(
                         text,
                         @"(?<prop>[A-Za-z]+)\s*=\s*""\{(?:Static|Dynamic)Resource\s+(?<key>[^}""]+?)\s*\}"""))
            {
                var prop = m.Groups["prop"].Value;
                var key = m.Groups["key"].Value.Trim();

                if (!ExpectedTypes.TryGetValue(prop, out var allowed)) continue;

                // Mövzu fayllarında elan olunmayan açar bu testin işi deyil — onu
                // `XamlResourceKeysDefinedTests` yoxlayır. Burada TİP müqayisə olunur.
                if (!declared.TryGetValue(key, out var actualType)) continue;

                checkedUsages++;
                if (!allowed.Contains(actualType, StringComparer.Ordinal))
                {
                    offenders.Add(
                        $"{name}: {prop}=\"{{...Resource {key}}}\" → açar <{actualType}> tipindədir, "
                        + $"gözlənilən: <{string.Join("> və ya <", allowed)}>");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "XAML xassəsinə YANLIŞ tipli resurs açarı verilib — bu, runtime-da "
            + "XamlParseException deməkdir (kompilyasiyada görünmür):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));

        Assert.True(
            checkedUsages >= MinimumUsagesChecked,
            $"Yalnız {checkedUsages} istifadə yoxlandı — gözlənilən ən azı {MinimumUsagesChecked}. "
            + "Skanın özü sınmış ola bilər.");
    }

    /// <summary>Mövzu fayllarındakı açar → elan tipi (məs. <c>Radius.Modal → CornerRadius</c>).</summary>
    private static IReadOnlyDictionary<string, string> CollectDeclaredResources()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(UiRoot(), "Themes"), "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            foreach (Match m in Regex.Matches(
                         text, @"<(?<type>[A-Za-z:]+)\s+x:Key=""(?<key>[^""]+)"""))
            {
                // İlk elan qalır: eyni açar light/dark fayllarında TƏKRARLANIR və tipi
                // eynidir — sonrakı üzərinə yazmaq heç nə dəyişmir, lakin qarışıqlıq yaradır.
                map.TryAdd(m.Groups["key"].Value, m.Groups["type"].Value);
            }
        }

        return map;
    }

    private static bool IsGenerated(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static string UiRoot() => Path.Combine(RepoRoot(), "src", "KompasOS.UI");

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Themes")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
