using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// BAĞLANTI ROLU KODUN TOXUNDUĞU HƏR CƏDVƏLƏ ÇATIR.
///
/// <para>
/// <b>Nə üçün bu qapı var.</b> Tətbiq bu gün <c>postgres</c> ilə qoşulur və o rolda
/// <c>rolbypassrls = true</c> — 104 RLS siyasəti həmin bağlantıya ümumiyyətlə təsir
/// etmir. Düzgün rol (<c>kompasos_app</c>) mövcuddur və canlı bazada sınandı: yad
/// şirkətin sətirləri gizlənir, öz şirkətinə yazı keçir, yad şirkətə yazı <c>42501</c>
/// ilə rədd olunur. Keçidə mane olan yeganə şey rolun NATAMAM hüquq matrisi idi —
/// dörd cədvəldə <c>GRANT</c> çatmırdı (2026-09-21 ölçüldü, 022 ilə bağlandı).
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı, niyə canlı baza deyil.</b> Boşluq məhz o an yaranır ki, yeni
/// bir sorğu yazılır və heç kim <c>GRANT</c>-ı əlavə etmir. CI-də baza yoxdur; həmin
/// an isə kod ilə miqrasiya faylları YANAŞIDIR. Ona görə qapı hər ikisini oxuyur:
/// koddan «hansı cədvələ hansı əməliyyat gedir», miqrasiyalardan «hansı hüquq verilib».
/// Uyğunsuzluq burada — istehsalatda «cədvəl yoxdur» görünən icazə xətası kimi deyil —
/// görünür.
/// </para>
///
/// <para>
/// <b><c>vendor.*</c> qəsdən kənardadır.</b> Həmin 12 cədvəl MƏRKƏZİ satıcı bazasındadır
/// (ayrıca <c>VENDOR_DB_DSN</c>). Müştəri bazasındakı bağlantı rolunun onlara çatmaması
/// qüsur deyil — əlavə qatdır.
/// </para>
/// </summary>
public class AppRoleCanReachEveryTableTheCodeUsesTests
{
    private const string Role = "kompasos_app";

    /// <summary>
    /// Kodun SQL mətnindən «cədvəl → əməliyyat» çıxarışı. Naxışlar sadədir, çünki
    /// repodakı SQL də sadədir: hər sorğu sxem adı ilə tam yazılır (<c>kompasos.x</c>).
    /// </summary>
    private static readonly (Regex Rx, string Priv)[] Usage =
    {
        (new(@"\b(?:from|join)\s+kompasos\.(\w+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "SELECT"),
        (new(@"\binsert\s+into\s+kompasos\.(\w+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "INSERT"),
        (new(@"\bupdate\s+kompasos\.(\w+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "UPDATE"),
        (new(@"\bdelete\s+from\s+kompasos\.(\w+)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "DELETE"),
    };

    /// <summary>Miqrasiyalardakı <c>GRANT … ON [TABLE] kompasos.x TO kompasos_app</c>.</summary>
    private static readonly Regex Granted = new(
        @"GRANT\s+(?<privs>[A-Za-z, ]+?)\s+ON\s+(?:TABLE\s+)?kompasos\.(?<table>\w+)\s+TO\s+" + Role,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Bütün cədvəllərə birdən verən forma: <c>ON ALL TABLES IN SCHEMA</c>.</summary>
    private static readonly Regex GrantedAll = new(
        @"GRANT\s+(?<privs>[A-Za-z, ]+?)\s+ON\s+ALL\s+TABLES\s+IN\s+SCHEMA\s+kompasos\s+TO\s+" + Role,
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Şərtli forma: <c>kompasos.__grant_if_exists('cədvəl', 'SELECT, INSERT')</c>.
    ///
    /// <para>
    /// <b>Niyə ayrıca naxış.</b> Bəzi cədvəllər sonrakı miqrasiyalarla gəlir və hələ
    /// tətbiq olunmamış ola bilər; olmayan cədvələ birbaşa <c>GRANT</c> bütün faylı
    /// dayandırardı. Qapı «dolayı yazılmış hər şeyi» anlamağa çalışmır — YALNIZ bu bir
    /// forma tanınır, çünki onu bu repo özü təyin edir və mənası birmənalıdır.
    /// </para>
    /// </summary>
    private static readonly Regex GrantedIfExists = new(
        @"__grant_if_exists\s*\(\s*'(?<table>\w+)'\s*,\s*'(?<privs>[A-Za-z, ]+)'\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact]
    public void Every_table_operation_in_code_has_a_matching_grant()
    {
        var needed = CodeUsage();
        Assert.True(needed.Count >= 60,
            $"Yalnız {needed.Count} cədvəl tapıldı — skan sınmış ola bilər (gözlənilən 60+).");

        var (granted, blanket) = MigrationGrants();
        Assert.True(granted.Count >= 60,
            $"Miqrasiyalarda yalnız {granted.Count} cədvəl üçün GRANT görünür — naxış sınmış ola bilər.");

        var gaps = new List<string>();
        foreach (var (table, privs) in needed.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            granted.TryGetValue(table, out var have);
            var missing = privs.Where(p => !blanket.Contains(p) && !(have?.Contains(p) ?? false))
                               .OrderBy(p => p, StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
                gaps.Add($"  GRANT {string.Join(", ", missing)} ON TABLE kompasos.{table} TO {Role};");
        }

        Assert.True(gaps.Count == 0,
            $"Kod bu cədvəllərə müraciət edir, lakin «{Role}» roluna həmin hüquq VERİLMƏYİB. "
            + "Rol keçidi ediləndə sorğu icazə xətası ilə dayanacaq və istifadəçiyə «cədvəl "
            + "yoxdur» kimi görünəcək. Yeni miqrasiya faylına əlavə edin:"
            + Environment.NewLine + string.Join(Environment.NewLine, gaps));
    }

    /// <summary>
    /// GƏLƏCƏK cədvəllər üçün <c>ALTER DEFAULT PRIVILEGES</c> qoyulub.
    /// Bu olmasa növbəti miqrasiya yeni cədvəl yaradanda rol onu görmür; qüsur yalnız
    /// istehsalatda üzə çıxır və səbəbi heç yerdə yazılmır.
    /// </summary>
    [Fact]
    public void Future_tables_are_covered_by_default_privileges()
    {
        Assert.Matches(
            new Regex(@"ALTER\s+DEFAULT\s+PRIVILEGES\s+IN\s+SCHEMA\s+kompasos\s+'?\s*\|*\s*'?GRANT\s+[A-Za-z, ]+ON\s+TABLES\s+TO\s+"
                      + Role, RegexOptions.IgnoreCase),
            AllMigrationText());
    }

    private static Dictionary<string, SortedSet<string>> CodeUsage()
    {
        var need = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var file in SourceFiles())
        {
            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));
            foreach (var (rx, priv) in Usage)
            {
                foreach (Match m in rx.Matches(text))
                {
                    var table = m.Groups[1].Value.ToLowerInvariant();
                    if (!need.TryGetValue(table, out var set))
                        need[table] = set = new SortedSet<string>(StringComparer.Ordinal);
                    set.Add(priv);
                }
            }
        }
        return need;
    }

    private static (Dictionary<string, SortedSet<string>> PerTable, SortedSet<string> Blanket) MigrationGrants()
    {
        var text = AllMigrationText();
        var perTable = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var blanket = new SortedSet<string>(StringComparer.Ordinal);

        foreach (Match m in Granted.Matches(text).Concat(GrantedIfExists.Matches(text)))
        {
            var table = m.Groups["table"].Value.ToLowerInvariant();
            if (!perTable.TryGetValue(table, out var set))
                perTable[table] = set = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var p in Privileges(m.Groups["privs"].Value)) set.Add(p);
        }

        foreach (Match m in GrantedAll.Matches(text))
        {
            foreach (var p in Privileges(m.Groups["privs"].Value)) blanket.Add(p);
        }

        return (perTable, blanket);
    }

    private static IEnumerable<string> Privileges(string list) =>
        list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToUpperInvariant())
            .Where(p => p is "SELECT" or "INSERT" or "UPDATE" or "DELETE" or "ALL")
            .SelectMany(p => p == "ALL"
                ? new[] { "SELECT", "INSERT", "UPDATE", "DELETE" }
                : new[] { p });

    private static string AllMigrationText()
    {
        var dir = Path.Combine(TestPaths.RepoRoot, "installer", "migrations");
        Assert.True(Directory.Exists(dir), $"Miqrasiya qovluğu tapılmadı: {dir}");
        return string.Join("\n", Directory.GetFiles(dir, "*.sql").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => File.ReadAllText(f, Encoding.UTF8)));
    }

    private static IEnumerable<string> SourceFiles()
    {
        foreach (var project in new[] { "KompasOS.Core", "KompasOS.Infrastructure", "KompasOS.UI" })
        {
            var root = Path.Combine(TestPaths.RepoRoot, "src", project);
            if (!Directory.Exists(root)) continue;

            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
                yield return file;
            }
        }
    }

    /// <summary>
    /// Şərhlər ÇIXARILIR: sənəd mətnində <c>kompasos.x</c> adları bol keçir və onlar
    /// sorğu deyil. Bu olmasa qapı öz izahatını «istifadə» kimi oxuyardı.
    /// </summary>
    private static string StripComments(string source)
    {
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(source, @"//[^\n]*", string.Empty);
    }
}
