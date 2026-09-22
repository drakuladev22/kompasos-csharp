using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// HƏR <c>async void</c> HANDLER TAM <c>try</c> İLƏ ÖRTÜLÜB.
///
/// <para>
/// <b>Niyə bu, WPF-də ÇÖKMƏ sinfidir.</b> <c>async void</c> metoddan sızan istisnanı
/// heç kim tuta bilmir: <c>Task</c> yoxdur, deməli <c>await</c> edən də yoxdur. İstisna
/// sinxronizasiya kontekstinə qayıdır və prosesi ÖLDÜRÜR — istifadəçi üçün bu, «proqram
/// bağlandı»dır, nə mesaj, nə jurnal sətri.
/// </para>
///
/// <para>
/// <b>Niyə qadağan etmirik.</b> WPF hadisə handler-ləri (<c>Click</c>, <c>Loaded</c>)
/// <c>void</c> imzası tələb edir — <c>async void</c> orada yeganə yoldur. Şərt odur ki,
/// GÖVDƏNİN HAMISI <c>try</c> ilə əhatə olunsun: ilk icra olunan ifadə <c>try</c>
/// olmalıdır. Bir sətir ondan kənarda qalsa (məsələn validasiya və ya
/// <c>DialogResult</c> setter-i) həmin sətrin istisnası prosesi öldürər — bu qüsur
/// layihədə bir dəfə artıq baş verib (bax <c>NewEmployeeWindow.Create_Click</c> şərhi).
/// </para>
///
/// <para>
/// Ölçüldü (2026-09-22): UI qatında <b>8</b> həqiqi <c>async void</c> metod var və
/// hamısı əhatəlidir. Bu qapı həmin vəziyyəti saxlayır.
/// </para>
/// </summary>
public class AsyncVoidHandlersAreFullyGuardedTests
{
    private static readonly Regex Declaration = new(
        @"^[ \t]*(?:private|public|protected|internal)?[ \t]*(?:static[ \t]+)?async[ \t]+void[ \t]+(?<name>\w+)",
        RegexOptions.Multiline | RegexOptions.Compiled);

    [Fact]
    public void Every_async_void_method_starts_with_try()
    {
        var offenders = new List<string>();
        var found = 0;

        foreach (var file in SourceFiles())
        {
            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));

            foreach (Match m in Declaration.Matches(text))
            {
                found++;
                if (BodyStartsWithTry(text, m.Index)) continue;

                offenders.Add($"{Path.GetFileName(file)} → {m.Groups["name"].Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "`async void` metodun gövdəsi tam `try` ilə örtülməyib. Oradan sızan istisnanı "
            + "HEÇ KİM tuta bilmir və proses ölür — istifadəçi üçün bu, səbəbsiz «proqram "
            + "bağlandı»dır. İlk ifadə `try` olmalıdır:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));

        // DÖŞƏMƏ: naxış sınıb sıfır metod tapmamalıdır — əks halda qapı boş yerə yaşıl olardı.
        Assert.True(found >= 5,
            $"Yalnız {found} `async void` tapıldı — naxış sınmış ola bilər (gözlənilən 5+).");
    }

    /// <summary>
    /// Elandan sonrakı ilk açılan mötərizədən sonra ilk MƏNALI ifadə <c>try</c>-dırmı.
    /// </summary>
    private static bool BodyStartsWithTry(string text, int declarationIndex)
    {
        var brace = text.IndexOf('{', declarationIndex);
        if (brace < 0) return false;

        foreach (var raw in text[(brace + 1)..].Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            return line.StartsWith("try", StringComparison.Ordinal);
        }
        return false;
    }

    private static IEnumerable<string> SourceFiles()
    {
        var root = Path.Combine(RepoRoot(), "src", "KompasOS.UI");
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            yield return file;
        }
    }

    private static string StripComments(string source)
    {
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(source, @"//[^\n]*", string.Empty);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
