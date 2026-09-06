using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Hər <c>{StaticResource X}</c> / <c>{DynamicResource X}</c> açarının REAL təyini olduğunu
/// sübut edir.
///
/// <para>
/// <b>NİYƏ BU TEST VAR.</b> Təyin olunmamış resurs açarı C# kompilyatoru üçün GÖRÜNMÜR:
/// build 0 xəbərdarlıqla keçir, 3060 test yaşıl qalır — çünki heç biri həmin XAML-ı
/// yükləmir. Qüsur yalnız istifadəçi o ekranı AÇANDA üzə çıxır: WPF
/// <c>InitializeComponent()</c> anında <c>ResourceReferenceKeyNotFoundException</c> atır,
/// <c>App.xaml.cs</c>-dəki <c>DispatcherUnhandledException</c> handler-i isə
/// <c>Handled=false</c> qoyur — yəni PROSES ÖLÜR, yazılmamış iş itir.
/// </para>
///
/// <para>
/// Bu real olaraq baş vermişdi. İki açar heç yerdə təyin olunmamışdı:
/// </para>
/// <list type="number">
///   <item><c>Text.SectionTitle</c> — dörd ekranda (Bayram Təqvimi, İllik Məzuniyyət
///     Təsdiqləri, Export Düzəlişləri, Üz Qeydiyyatı). Yan menyuda görünürdülər, klik
///     proqramı bağlayırdı.</item>
///   <item><c>EqualsIntConverter</c> — Kill-Switch sihirbazında; yəni ödəməyən tenant-ı
///     uzaqdan söndürmək üçün yeganə alət heç vaxt açıla bilməmişdi.</item>
/// </list>
///
/// <para>
/// <b>Niyə skrinşot aləti tutmadı:</b> <c>--capture-screens</c> route siyahısı bu ekranları
/// əhatə etmir və <c>catch</c> bloku çökməni udur. Mətn skanı isə bütün 104 XAML-ı bir
/// saniyəyə yoxlayır və yeni ekran yazan hər kəs (insan və ya agent) qaydanı avtomatik alır.
/// </para>
/// </summary>
public class XamlResourceKeysDefinedTests
{
    /// <summary>
    /// MaterialDesignThemes-in ÖZ stil açarları. Onlar bizim XAML-da deyil, paketin
    /// <c>App.xaml</c>-a merge olunmuş lüğətlərində təyin olunur — mətn skanı onları
    /// «təyin olunmayıb» kimi görər, halbuki runtime-da mövcuddur.
    ///
    /// <para>
    /// Siyahı QƏSDƏN prefiks yoxlamasıdır, ad-bə-ad deyil: paket yeni stil əlavə edəndə
    /// test yalançı qırmızı verməsin. Bizim öz açarlarımız bu prefiksi HEÇ VAXT daşımır —
    /// layihə konvensiyası <c>Text.*</c>, <c>Button.*</c>, <c>Padding.*</c> formasıdır.
    /// </para>
    /// </summary>
    private const string ThirdPartyPrefix = "MaterialDesign";

    private static readonly Regex UsagePattern = new(
        @"\{\s*(?:StaticResource|DynamicResource)\s+([^},\s]+)\s*[},]",
        RegexOptions.Compiled);

    private static readonly Regex KeyPattern = new(
        @"x:Key=""([^""]+)""",
        RegexOptions.Compiled);

    [Fact]
    public void Every_StaticResource_Key_Used_In_Xaml_Is_Actually_Defined()
    {
        var files = XamlFiles().ToList();
        Assert.True(files.Count > 50, $"XAML faylları tapılmadı (yalnız {files.Count}) — test yolu sınıqdır.");

        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
            foreach (Match m in KeyPattern.Matches(File.ReadAllText(file)))
                defined.Add(m.Groups[1].Value);

        var offenders = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in UsagePattern.Matches(text))
            {
                var key = m.Groups[1].Value;
                if (key.StartsWith(ThirdPartyPrefix, StringComparison.Ordinal)) continue;
                if (defined.Contains(key)) continue;

                // Sətir nömrəsi: qüsuru tapmaq üçün fayl adı tək başına azdır.
                var line = text.Take(m.Index).Count(c => c == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line} → {{StaticResource {key}}}");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Təyin olunmamış XAML resurs açarı — həmin ekran açılanda proses ÖLÜR:\n  "
            + string.Join("\n  ", offenders.Distinct().OrderBy(x => x)));
    }

    private static IEnumerable<string> XamlFiles()
    {
        var ui = Path.Combine(RepoRoot(), "src", "KompasOS.UI");
        return Directory.EnumerateFiles(ui, "*.xaml", SearchOption.AllDirectories)
            // `obj/`-dakı generasiya olunmuş nüsxələr mənbə deyil.
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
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
