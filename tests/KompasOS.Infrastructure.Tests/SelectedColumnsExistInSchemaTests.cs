using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SQL-İN SEÇDİYİ HƏR SADƏ SÜTUN ADI SXEMDƏ MÖVCUDDUR.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseExportCorrectionRepository.ListForRangeAsync</c>
/// <c>kompasos.export_manual_corrections</c>-dan <c>created_at</c> seçirdi; canlı sütunun adı
/// isə <c>corrected_at</c>-dır. Nəticə: «İxrac Düzəlişləri» ekranı HƏR açılışda
/// <c>42703: column "created_at" does not exist</c> ilə düşürdü — yəni ekran HEÇ VAXT
/// işləməmişdi. Build yaşıl, 3250+ test yaşıl idi; qüsur yalnız canlı bazaya bağlı
/// skrinşot qaçışının jurnalında göründü.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı kifayətdir:</b> sxem faylı repodadır, sütun adları isə sabit
/// sətirlərdədir — uyğunsuzluğu tapmaq üçün DB bağlantısı lazım deyil. Test bağlantısız
/// CI-də də işləyir.
/// </para>
///
/// <para>
/// <b>QƏSDƏN DAR:</b> yalnız <b>ixtisassız sadə identifikator</b> yoxlanılır
/// (<c>created_at</c>). Aşağıdakılar ATILIR, çünki onları düzgün yoxlamaq üçün SQL parseri
/// lazımdır və yanlış xəbərdarlıq testi mənasızlaşdırardı:
/// </para>
/// <list type="bullet">
///   <item><c>alias.col</c> — JOIN-lu sorğuda sütun BAŞQA cədvələ aid ola bilər;</item>
///   <item>ifadələr (<c>count(*)</c>, <c>COALESCE(...)</c>, <c>x::text</c>, <c>CASE</c>);</item>
///   <item>interpolasiya ilə qurulan sütun adları (<c>{c.OccurredAt}</c>) — onlar
///         <c>information_schema</c> kəşfindən gəlir və sxem-adaptivdir (CLAUDE.md §4).</item>
/// </list>
/// <para>
/// Darlıq zəifllik deyil: yuxarıdakı REAL qüsur məhz bu dar hala düşür və gündəlik
/// kopyala-yapışdır səhvləri də elə buradadır.
/// </para>
/// </summary>
public sealed class SelectedColumnsExistInSchemaTests
{
    /// <summary>
    /// Yoxlanan sütun sayının aşağı həddi — skan sınıb sıfır tapsaydı test sükutla
    /// mənasızlaşardı (ən təhlükəli yalançı təhlükəsizlik).
    /// </summary>
    private const int MinimumColumnsExpected = 100;

    /// <summary>
    /// SQL açar sözləri sütun kimi oxunmamalıdır — <c>SELECT DISTINCT x</c>,
    /// <c>SELECT 1</c> və s.
    /// </summary>
    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "distinct", "all", "null", "true", "false", "case", "when", "then", "else", "end",
        "as", "from", "select", "exists", "not", "and", "or", "count", "coalesce", "greatest",
        "least", "sum", "min", "max", "avg", "now", "current_date", "current_timestamp",
    };

    [Fact]
    public void Every_simple_selected_column_exists_in_the_schema()
    {
        var known = CollectSchemaColumns();
        var referenced = CollectSelectedColumns();

        var missing = new List<string>();
        var checkedCount = 0;

        foreach (var (table, column, file) in referenced)
        {
            // Sxemdə ümumiyyətlə tanınmayan obyekt bu testin işi DEYİL — cədvəlin
            // mövcudluğunu `LiveSchemaTableContractTests` yoxlayır. Burada onu təkrar
            // bildirmək eyni qüsuru iki yerdə səs-küyə çevirərdi.
            if (!known.TryGetValue(table, out var columns)) continue;

            checkedCount++;
            if (!columns.Contains(column))
                missing.Add($"{file} → kompasos.{table}.{column}");
        }

        Assert.True(
            missing.Count == 0,
            "SQL bu sütunları seçir, lakin onlar sxemdə YOXDUR — sorğu hər çağırışda 42703 ilə düşür:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, missing.Distinct().OrderBy(x => x, StringComparer.Ordinal)));

        Assert.True(
            checkedCount >= MinimumColumnsExpected,
            $"Yalnız {checkedCount} sütun yoxlandı — gözlənilən ən azı {MinimumColumnsExpected}. "
            + "Skanın özü sınmış ola bilər.");
    }

    // ─────────────────────────── skan ───────────────────────────

    /// <summary>
    /// Mənbədəki <c>SELECT … FROM kompasos.&lt;ad&gt;</c> fraqmentlərindən sadə sütun
    /// adlarını çıxarır.
    /// </summary>
    private static IReadOnlyList<(string Table, string Column, string File)> CollectSelectedColumns()
    {
        var result = new List<(string, string, string)>();

        foreach (var file in Directory.EnumerateFiles(
                     InfrastructureRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var src = File.ReadAllText(file, Encoding.UTF8);
            var name = Path.GetFileName(file);

            foreach (Match m in Regex.Matches(
                         src,
                         @"\bSELECT\s+(?<cols>[^;]*?)\s+FROM\s+kompasos\.(?<table>[a-z_][a-z0-9_]*)",
                         RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var cols = m.Groups["cols"].Value;

                // Sətir birləşdirməsi (`"…" + "…"`), interpolasiya və şərh sərhədləri —
                // bu fraqment artıq etibarlı SELECT siyahısı deyil.
                if (cols.Contains('"', StringComparison.Ordinal)) continue;
                if (cols.Contains('{', StringComparison.Ordinal)) continue;
                if (cols.Contains("//", StringComparison.Ordinal)) continue;

                var table = m.Groups["table"].Value.ToLowerInvariant();
                foreach (var column in SimpleColumns(cols))
                    result.Add((table, column, name));
            }
        }

        return result;
    }

    /// <summary>
    /// Vergüllə ayrılmış siyahıdan YALNIZ ixtisassız sadə identifikatorları qaytarır.
    /// Mötərizə dərinliyi izlənilir ki, <c>COALESCE(a, b)</c> daxilindəki vergül
    /// siyahını bölməsin.
    /// </summary>
    private static IEnumerable<string> SimpleColumns(string columnList)
    {
        var depth = 0;
        var current = new StringBuilder();
        var items = new List<string>();

        foreach (var ch in columnList)
        {
            if (ch == '(') depth++;
            else if (ch == ')') depth--;

            if (ch == ',' && depth == 0)
            {
                items.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        items.Add(current.ToString());

        foreach (var raw in items)
        {
            var item = raw.Trim();
            if (item.Length == 0) continue;

            // Sadə identifikator: hərf/rəqəm/alt xətt. Nöqtə, mötərizə, boşluq, kolon —
            // hamısı «bu, sadə sütun deyil» deməkdir.
            if (!Regex.IsMatch(item, @"^[A-Za-z_][A-Za-z0-9_]*$")) continue;
            if (SqlKeywords.Contains(item)) continue;

            yield return item.ToLowerInvariant();
        }
    }

    // ─────────────────────────── sxem ───────────────────────────

    /// <summary>
    /// Miqrasiya fayllarından cədvəl → sütun dəsti qurur.
    ///
    /// <para>
    /// <b>Bütün fayllar oxunur, yalnız baza sxemi yox:</b> sonrakı miqrasiyalar sütun əlavə
    /// edir (məsələn 006-da <c>target_roles</c>). Yalnız baza faylı oxunsaydı, düzgün kod
    /// yanlış yerə düşərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Görünüşlər (<c>v_*</c>) fərqli işlənir:</b> onların çıxış sütunları ifadə ola bilər
    /// (<c>next_payment_date - CURRENT_DATE AS days_until_due</c>), ona görə tərifin bütün
    /// söz-identifikatorları «tanınan» sayılır. Bu, zəif, LAKİN yalançı xəbərdarlıq
    /// verməyən yoxlamadır: səhv yazılmış ad yenə tutulur.
    /// </para>
    /// </summary>
    private static IReadOnlyDictionary<string, HashSet<string>> CollectSchemaColumns()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(MigrationsRoot(), "*.sql"))
        {
            var sql = File.ReadAllText(file, Encoding.UTF8);

            // CREATE TABLE [IF NOT EXISTS] kompasos.x ( … );
            foreach (Match m in Regex.Matches(
                         sql,
                         @"CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?kompasos\.(?<table>[a-z_][a-z0-9_]*)\s*\((?<body>.*?)\n\);",
                         RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var set = Ensure(map, m.Groups["table"].Value);
                foreach (var line in m.Groups["body"].Value.Split('\n'))
                {
                    var trimmed = line.Trim();
                    var col = Regex.Match(trimmed, @"^(?<c>[a-z_][a-z0-9_]*)\s");
                    if (!col.Success) continue;
                    var candidate = col.Groups["c"].Value;
                    // `CONSTRAINT`, `PRIMARY`, `UNIQUE`, `FOREIGN`, `CHECK` sütun deyil.
                    if (IsTableLevelKeyword(candidate)) continue;
                    set.Add(candidate);
                }
            }

            // ALTER TABLE kompasos.x ADD COLUMN [IF NOT EXISTS] y …, ADD COLUMN … z …;
            //
            // Bir ifadədə BİR NEÇƏ sütun ola bilər (vergüllə ayrılmış). Əvvəlki naxış
            // `ALTER TABLE`-dan dərhal sonra GƏLƏN tək `ADD COLUMN`-u tuturdu, ona görə
            // eyni ifadədəki ikinci sütun sxemdə YOXMUŞ kimi görünürdü. Yalançı xəta bu
            // testi tamamilə mənasızlaşdırır: operator onu «yenə səhv siqnal» sayıb
            // baxmamağa öyrəşir və REAL 42703 də həmin siyahıda itir.
            //
            // Ona görə əvvəlcə ifadənin GÖVDƏSİ ayrılır, sonra gövdə daxilində hər
            // `ADD COLUMN` bəndi ayrıca oxunur.
            foreach (Match m in Regex.Matches(
                         sql,
                         @"ALTER\s+TABLE\s+kompasos\.(?<table>[a-z_][a-z0-9_]*)(?<body>[^;]*);",
                         RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var altered = Ensure(map, m.Groups["table"].Value);
                foreach (Match col in Regex.Matches(
                             m.Groups["body"].Value,
                             @"ADD\s+COLUMN\s+(?:IF\s+NOT\s+EXISTS\s+)?(?<c>[a-z_][a-z0-9_]*)",
                             RegexOptions.Singleline | RegexOptions.IgnoreCase))
                {
                    altered.Add(col.Groups["c"].Value);
                }
            }

            // CREATE [OR REPLACE] VIEW kompasos.v_x … AS SELECT … ;
            foreach (Match m in Regex.Matches(
                         sql,
                         @"CREATE\s+(?:OR\s+REPLACE\s+)?VIEW\s+kompasos\.(?<table>[a-z_][a-z0-9_]*)(?<body>.*?);",
                         RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var set = Ensure(map, m.Groups["table"].Value);
                foreach (Match word in Regex.Matches(m.Groups["body"].Value, @"[a-z_][a-z0-9_]*"))
                    set.Add(word.Value);
            }
        }

        return map;
    }

    private static bool IsTableLevelKeyword(string word) =>
        word.Equals("constraint", StringComparison.OrdinalIgnoreCase)
        || word.Equals("primary", StringComparison.OrdinalIgnoreCase)
        || word.Equals("unique", StringComparison.OrdinalIgnoreCase)
        || word.Equals("foreign", StringComparison.OrdinalIgnoreCase)
        || word.Equals("check", StringComparison.OrdinalIgnoreCase)
        || word.Equals("exclude", StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> Ensure(Dictionary<string, HashSet<string>> map, string table)
    {
        if (!map.TryGetValue(table, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            map[table] = set;
        }

        return set;
    }

    private static string MigrationsRoot() =>
        Path.Combine(RepoRoot(), "installer", "migrations");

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
