using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// BEFORE UPDATE TRIGGERİ DƏYİŞİKLİYİ UDMUR.
///
/// <para>
/// <b>Nə sınmışdı (2026-09-21).</b> <c>kompasos.positions</c> üzərindəki
/// <c>enforce_position_template_protection</c> BEFORE DELETE OR UPDATE triggeri hər
/// halda <c>RETURN OLD</c> edirdi. PL/pgSQL-də BEFORE UPDATE triggerinin qaytardığı
/// sətir YAZILAN sətirdir — <c>OLD</c> qaytarmaq «dəyişikliyi at» deməkdir. Cədvələ
/// edilən hər <c>UPDATE</c> ləğv olunurdu.
/// </para>
///
/// <para>
/// <b>Niyə bu qüsur sinfi ayrıca qapı tələb edir.</b> Postgres yenə «1 sətir dəyişdi»
/// qaytarır: xəta yoxdur, log təmizdir, ekran «yadda saxlanıldı» yazır. Nə tətbiq
/// testi, nə inteqrasiya testi bunu SƏBƏB kimi göstərmir — yalnız nəticəni («dəyər
/// dəyişmədi») görür, o da uzun müddət başqa bir qüsura yazılır. Burada isə səbəb
/// birbaşa mətndədir: funksiyanın UPDATE yolunda <c>RETURN NEW</c> olmalıdır.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı.</b> CI-də baza yoxdur, lakin trigger tərifi də, funksiya gövdəsi
/// də miqrasiya fayllarındadır — yəni sual tam offline cavablanır.
/// </para>
/// </summary>
public class BeforeUpdateTriggerDoesNotSwallowTheChangeTests
{
    /// <summary><c>CREATE TRIGGER … BEFORE … UPDATE … EXECUTE FUNCTION f()</c>.</summary>
    private static readonly Regex TriggerDef = new(
        @"CREATE\s+(?:OR\s+REPLACE\s+)?TRIGGER\s+(?<trigger>\w+)\s+BEFORE\s+(?<events>[^\n]*?)\s+ON\s+"
        + @"(?:kompasos\.)?(?<table>\w+)(?<rest>.*?)EXECUTE\s+(?:PROCEDURE|FUNCTION)\s+(?:kompasos\.)?(?<fn>\w+)\s*\(",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>Dollar-sitatlı funksiya gövdəsi; etiket (<c>$function$</c>, <c>$$</c>) tutulur.</summary>
    private static readonly Regex FunctionDef = new(
        @"CREATE\s+(?:OR\s+REPLACE\s+)?FUNCTION\s+(?:kompasos\.)?(?<name>\w+)\s*\("
        + @"(?<sig>[^)]*)\)(?<mid>.*?)(?<tag>\$\w*\$)(?<body>.*?)\k<tag>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    [Fact]
    public void Every_before_update_trigger_function_can_return_NEW()
    {
        var bodies = LatestFunctionBodies();
        Assert.True(bodies.Count >= 40,
            $"Yalnız {bodies.Count} funksiya tapıldı — skan sınmış ola bilər (gözlənilən 40+).");

        var triggers = BeforeUpdateTriggers();
        Assert.True(triggers.Count >= 10,
            $"Yalnız {triggers.Count} BEFORE UPDATE trigger tapıldı — naxış sınmış ola bilər.");

        var offenders = new List<string>();
        foreach (var (trigger, table, fn) in triggers)
        {
            if (!bodies.TryGetValue(fn, out var body)) continue;   // gövdə başqa yerdə (base schema dump-ı)

            if (CanProduceNew(StripSqlComments(body))) continue;

            offenders.Add($"  {table}.{trigger} → {fn}() — UPDATE yolu «NEW» qaytara bilmir");
        }

        Assert.True(offenders.Count == 0,
            "BEFORE UPDATE triggeri «RETURN OLD» qaytarır: yazılan sətir KÖHNƏSİ olur, yəni "
            + "dəyişiklik sükutla atılır və Postgres yenə «1 sətir» deyir — tətbiq uğur görür, "
            + "baza dəyişmir. UPDATE yolunda «RETURN NEW» olmalıdır:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));
    }

    /// <summary>
    /// QAPININ ÖZ HƏSSASLIĞI — boş yerə yaşıl olmadığının sübutu.
    ///
    /// <para>
    /// Yuxarıdakı qapı indi keçir, çünki <c>023</c> funksiyanı düzəldib. Amma bu, qaydanın
    /// qüsuru TANIDIĞINI göstərmir — naxış sınsaydı da eyni cür yaşıl olardı. Sınıq gövdə
    /// hələ <c>00-base-schema.sql</c>-dədir (generasiya olunan fayl, əl ilə redaktə edilmir),
    /// ona görə o, canlı nümunə kimi işlədilir: qayda onu SINIQ saymalıdır.
    /// </para>
    /// </summary>
    [Fact]
    public void The_rule_still_recognises_the_bug_it_was_written_for()
    {
        var baseSchema = File.ReadAllText(
            Path.Combine(TestPaths.RepoRoot, "installer", "migrations", "00-base-schema.sql"), Encoding.UTF8);

        var broken = FunctionDef.Matches(baseSchema)
            .FirstOrDefault(m => m.Groups["name"].Value.Equals(
                "enforce_position_template_protection", StringComparison.OrdinalIgnoreCase));

        Assert.True(broken is not null,
            "`00-base-schema.sql`-də `enforce_position_template_protection` tapılmadı — "
            + "funksiya adı dəyişibsə bu özünü-yoxlama yenilənməlidir.");

        Assert.False(CanProduceNew(StripSqlComments(broken!.Groups["body"].Value)),
            "Qayda köhnə (sınıq) gövdəni artıq qüsur saymır — yəni əsas qapı da boş yerə "
            + "yaşıl ola bilər. Əvvəl `CanProduceNew` düzəldilməlidir.");
    }

    /// <summary>
    /// UPDATE yolu <c>NEW</c> qaytara bilirmi?
    ///
    /// <para>
    /// Sual «<c>RETURN NEW</c> yazılıbmı» DEYİL — repoda üç qanuni forma var və hər
    /// üçü düzgündür:
    /// </para>
    /// <list type="bullet">
    ///   <item><c>RETURN NEW</c> — birbaşa.</item>
    ///   <item><c>v_result := NEW; … RETURN v_result;</c> — <c>enforce_position_flag_hierarchy</c>
    ///         DELETE və UPDATE yollarını bir dəyişəndə birləşdirir.</item>
    ///   <item>Heç bir <c>RETURN</c> yoxdur, funksiya şərtsiz <c>RAISE EXCEPTION</c> edir —
    ///         <c>enforce_append_only</c> kimi: UPDATE onsuz da qadağandır, ona görə
    ///         «dəyişiklik udulur» problemi yaranmır.</item>
    /// </list>
    /// <para>
    /// <c>RETURN NULL</c> da qəbul edilir: «bu sətri yazma» qəsdli seçimdir.
    /// </para>
    /// </summary>
    private static bool CanProduceNew(string body)
    {
        if (Regex.IsMatch(body, @"\bRETURN\s+NEW\b", RegexOptions.IgnoreCase)) return true;
        if (Regex.IsMatch(body, @"\bRETURN\s+NULL\b", RegexOptions.IgnoreCase)) return true;

        var returnsAnything = Regex.IsMatch(body, @"\bRETURN\b", RegexOptions.IgnoreCase);
        var alwaysRaises = Regex.IsMatch(body, @"\bRAISE\s+EXCEPTION\b", RegexOptions.IgnoreCase);
        if (!returnsAnything && alwaysRaises) return true;

        var carriers = Regex.Matches(body, @"(?<var>\w+)\s*:=\s*NEW\s*;", RegexOptions.IgnoreCase)
            .Select(m => m.Groups["var"].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Regex.Matches(body, @"\bRETURN\s+(?<var>\w+)\s*;", RegexOptions.IgnoreCase)
            .Any(m => carriers.Contains(m.Groups["var"].Value));
    }

    private static List<(string Trigger, string Table, string Function)> BeforeUpdateTriggers()
    {
        var found = new List<(string, string, string)>();
        foreach (Match m in TriggerDef.Matches(AllMigrationText()))
        {
            var events = m.Groups["events"].Value;
            if (!Regex.IsMatch(events, @"\bUPDATE\b", RegexOptions.IgnoreCase)) continue;
            found.Add((m.Groups["trigger"].Value, m.Groups["table"].Value, m.Groups["fn"].Value));
        }
        return found;
    }

    /// <summary>
    /// Ad başına SON tərif. <c>CREATE OR REPLACE</c> sonrakı faylda əvvəlkini əvəz edir,
    /// ona görə fayllar ada görə sıralanır və sonuncu qalib gəlir — 023-ün 00-base-schema
    /// içindəki köhnə variantı əvəz etməsi məhz belə görünür.
    /// </summary>
    private static Dictionary<string, string> LatestFunctionBodies()
    {
        var bodies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in MigrationFiles())
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            foreach (Match m in FunctionDef.Matches(text))
                bodies[m.Groups["name"].Value] = m.Groups["body"].Value;
        }
        return bodies;
    }

    private static IEnumerable<string> MigrationFiles()
    {
        var dir = Path.Combine(TestPaths.RepoRoot, "installer", "migrations");
        Assert.True(Directory.Exists(dir), $"Miqrasiya qovluğu tapılmadı: {dir}");
        return Directory.GetFiles(dir, "*.sql").OrderBy(f => f, StringComparer.Ordinal);
    }

    private static string AllMigrationText() =>
        string.Join("\n", MigrationFiles().Select(f => File.ReadAllText(f, Encoding.UTF8)));

    private static string StripSqlComments(string sql)
    {
        sql = Regex.Replace(sql, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(sql, @"--[^\n]*", string.Empty);
    }
}
