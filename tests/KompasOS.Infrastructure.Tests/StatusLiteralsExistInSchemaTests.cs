using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SQL-DƏ MÜQAYİSƏ EDİLƏN HƏR STATUS ETİKETİ SXEMDƏ MÖVCUDDUR.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>OneCSyncWorker</c> server siyahısını
/// <c>WHERE status &lt;&gt; 'DISABLED'</c> ilə oxuyurdu, lakin
/// <c>kompasos.erp_server_status</c> enum-unun yalnız üç etiketi var:
/// <c>ACTIVE</c>, <c>INACTIVE</c>, <c>ERROR</c>. Nəticədə hər sinxron tiki
/// <c>22P02: invalid input value for enum</c> ilə düşürdü — yəni <b>1C sinxronu heç vaxt
/// işləmirdi</b>. Kod kompilyasiya olunurdu, bütün testlər yaşıl idi; qüsur yalnız canlı
/// bazaya bağlı işə salma jurnalında görünürdü.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı kifayətdir:</b> etiket sabit sətirdir və sxem faylı repodadır —
/// uyğunsuzluğu tapmaq üçün DB bağlantısı lazım deyil. Bu testin ƏSAS dəyəri odur ki, o,
/// bağlantısız CI-də də işləyir; real DB tələb edən inteqrasiya testləri isə yalnız sirr
/// veriləndə qaçır (bax CLAUDE.md §10).
/// </para>
/// </summary>
public sealed class StatusLiteralsExistInSchemaTests
{
    /// <summary>
    /// SQLite növbəsi Postgres sxeminə AİD DEYİL — onun öz status dəyərləri var
    /// (<c>PROCESSING</c>, <c>UPLOADED</c>) və onları burada axtarmaq yalançı xəta verərdi.
    /// </summary>
    private static readonly string[] NonPostgresSources = { "SqliteEvidenceUploadQueue.cs" };

    /// <summary>
    /// Yoxlanan etiketlərin aşağı həddi — skan sınıb sıfır tapsaydı test sükutla
    /// mənasızlaşardı (ən təhlükəli yalançı təhlükəsizlik).
    /// </summary>
    private const int MinimumLiteralsExpected = 30;

    [Fact]
    public void Every_status_literal_compared_in_sql_exists_in_the_base_schema()
    {
        var schema = File.ReadAllText(SchemaPath(), Encoding.UTF8);
        var found = CollectStatusLiterals();

        var missing = found
            .Where(x => !schema.Contains($"'{x.Literal}'", StringComparison.Ordinal))
            .Select(x => $"{x.File} → '{x.Literal}'")
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "SQL bu status etiketlərini müqayisə edir, lakin onlar baza sxemində YOXDUR — " +
            "enum sütununda bu, hər sorğuda 22P02 deməkdir:" +
            Environment.NewLine + string.Join(Environment.NewLine, missing));

        Assert.True(
            found.Count >= MinimumLiteralsExpected,
            $"Yalnız {found.Count} status etiketi tapıldı — gözlənilən ən azı " +
            $"{MinimumLiteralsExpected}. Skanın özü sınmış ola bilər.");
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static IReadOnlyList<(string Literal, string File)> CollectStatusLiterals()
    {
        var result = new List<(string, string)>();

        foreach (var file in Directory.EnumerateFiles(InfrastructureRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (NonPostgresSources.Contains(name, StringComparer.Ordinal)) continue;

            var src = File.ReadAllText(file, Encoding.UTF8);

            // `status = 'X'`, `status <> 'X'`, `status != 'X'`
            foreach (Match m in Regex.Matches(src, @"\bstatus\s*(?:<>|!=|=)\s*'(?<lit>[A-Z_]{3,})'"))
                result.Add((m.Groups["lit"].Value, name));

            // `status IN ('X', 'Y')`
            foreach (Match m in Regex.Matches(src, @"\bstatus\s+IN\s*\((?<body>[^)]*)\)", RegexOptions.IgnoreCase))
            {
                foreach (Match lit in Regex.Matches(m.Groups["body"].Value, @"'(?<lit>[A-Z_]{3,})'"))
                    result.Add((lit.Groups["lit"].Value, name));
            }
        }

        return result;
    }

    private static string SchemaPath() =>
        Path.Combine(RepoRoot(), "installer", "migrations", "00-base-schema.sql");

    private static string InfrastructureRoot() =>
        Path.Combine(RepoRoot(), "src", "KompasOS.Infrastructure");

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "installer", "migrations", "00-base-schema.sql")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
