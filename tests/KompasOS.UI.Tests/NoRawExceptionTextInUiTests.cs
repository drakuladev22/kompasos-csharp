using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — <c>catch (Exception ex)</c> blokundan XAM istisna mətni ekrana çıxmır.
///
/// <para>
/// <b>Nə sınmışdı:</b> 45 ViewModel <c>StatusMessage = $"…: {ex.Message}"</c> yazırdı.
/// Npgsql istisnası düşəndə istifadəçi bunu görürdü:
/// <c>Xəta: 23503: insert or update on table "audit_logs" violates foreign key constraint
/// "audit_logs_actor_id_fkey"</c> — ardınca da <c>DETAIL:</c> sətri. Skrinşot qaçışında
/// Audit və Benchmark ekranlarında AÇIQ göründü.
/// </para>
///
/// <para>
/// <b>İki ayrı zərər:</b> (1) cədvəl və məhdudiyyət adları sxemin daxili quruluşudur və
/// ekranda olmamalıdır; (2) «violates foreign key constraint» mağaza menecerinə heç nə
/// demir — nə baş verdiyini də, nə edəcəyini də göstərmir.
/// </para>
///
/// <para>
/// <b>Niyə yalnız <c>catch (Exception …)</c>:</b> TİPLİ catch-lar (məsələn
/// <c>UnauthorizedAccessException</c>, <c>NotSupportedException</c>, domen istisnaları)
/// BİZİM atdığımız istisnaları tutur və onların mətni elə istifadəçi mesajıdır —
/// Azərbaycanca yazılıb və nə etmək lazım olduğunu deyir. Onları qadağan etmək faydalı
/// məlumatı itirərdi. Sızma riski yalnız catch-all blokdadır, çünki oraya Npgsql/şəbəkə
/// istisnası düşür.
/// </para>
///
/// <para>
/// Doğru yol: <c>UserFacingError.Describe(ex, "Ön söz")</c> — o, öz mesajlarımızı olduğu
/// kimi buraxır, texniki istisnaları isə ümumi sətirlə əvəzləyir.
/// </para>
/// </summary>
public class NoRawExceptionTextInUiTests
{
    /// <summary>
    /// Yoxlanan catch-all blokların aşağı həddi — skan sınıb sıfır tapsaydı test sükutla
    /// mənasızlaşardı (ən təhlükəli yalançı təhlükəsizlik).
    /// </summary>
    private const int MinimumCatchAllBlocksExpected = 60;

    /// <summary>
    /// <c>catch (Exception ex)</c> blokunun BAŞLANĞICI. Filtr (<c>when (…)</c>) olan hallar
    /// da daxildir — onlarda da eyni istisna tipi tutulur.
    /// </summary>
    private static readonly Regex CatchAll =
        new(@"catch\s*\(\s*Exception\s+(?<var>[A-Za-z_][A-Za-z0-9_]*)\s*\)", RegexOptions.Compiled);

    [Fact]
    public void Catch_all_bloklarında_xam_istisna_mətni_ekrana_yazılmır()
    {
        var offenders = new List<string>();
        var blocks = 0;

        foreach (var file in Directory.EnumerateFiles(ViewModelsRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            var name = Path.GetFileName(file);

            for (var i = 0; i < lines.Length; i++)
            {
                var m = CatchAll.Match(lines[i]);
                if (!m.Success) continue;

                blocks++;
                var variable = m.Groups["var"].Value;
                var usage = new Regex(@"\b" + Regex.Escape(variable) + @"\.Message\b");

                foreach (var (line, number) in BlockLines(lines, i))
                {
                    if (!usage.IsMatch(line)) continue;

                    // Jurnal çağırışı istisnadır: TAM detal məhz orada qalmalıdır.
                    if (line.Contains("_log.", StringComparison.Ordinal)) continue;
                    if (line.Contains("Log.", StringComparison.Ordinal)) continue;

                    offenders.Add($"{name}:{number}: {line.Trim()}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Bu sətirlər `catch (Exception …)` blokundan XAM istisna mətnini ekrana verir — "
            + "Npgsql xətasında cədvəl/məhdudiyyət adları istifadəçiyə görünür. "
            + "`UserFacingError.Describe(ex, \"Ön söz\")` istifadə edin:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));

        Assert.True(
            blocks >= MinimumCatchAllBlocksExpected,
            $"Yalnız {blocks} catch-all blok tapıldı — gözlənilən ən azı "
            + $"{MinimumCatchAllBlocksExpected}. Skanın özü sınmış ola bilər.");
    }

    /// <summary>
    /// <paramref name="catchLine"/>-dan başlayan blokun sətirlərini qaytarır — mötərizə
    /// dərinliyi ilə. Sadə «növbəti N sətir» yanaşması blokdan KƏNARA çıxıb yalançı
    /// xəbərdarlıq verərdi.
    /// </summary>
    private static IEnumerable<(string Line, int Number)> BlockLines(string[] lines, int catchLine)
    {
        var depth = 0;
        var started = false;

        for (var i = catchLine; i < lines.Length; i++)
        {
            var line = lines[i];

            foreach (var ch in line)
            {
                if (ch == '{') { depth++; started = true; }
                else if (ch == '}') depth--;
            }

            if (i > catchLine) yield return (line, i + 1);

            // Tək sətirli blok (`catch (Exception ex) { X = ex.Message; }`) da tutulmalıdır.
            if (i == catchLine && line.Contains(".Message", StringComparison.Ordinal))
                yield return (line, i + 1);

            if (started && depth <= 0) yield break;
        }
    }

    private static string ViewModelsRoot() =>
        Path.Combine(RepoRoot(), "src", "KompasOS.UI", "ViewModels");

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "ViewModels")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
