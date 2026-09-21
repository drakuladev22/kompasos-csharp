using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Vendor;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// TELEMETRİYA SORĞULARININ VAXT SÜTUNU SXEMLƏ UYĞUNDUR.
///
/// <para>
/// <b>Nə sınmışdı (canlı bazada tapıldı, 2026-09-21).</b>
/// <see cref="SupabaseTelemetryMetricsSource.ConflictsSql"/> <c>created_at</c> yazırdı,
/// <c>sync_conflicts</c> cədvəlində isə sütunun adı <c>detected_at</c>-dır. Postgres hər
/// tikdə <c>42703: column "created_at" does not exist</c> qaytarırdı.
/// </para>
///
/// <para>
/// <b>Niyə uzun müddət görünmədi.</b> Metrik oxunmayanda SIFIR sayılır — bu, qəsdəndir
/// (bir metrik bütün telemetriya tikini dağıtmamalıdır). Nəticədə vendor panelində
/// «konflikt: 0» görünürdü: rəqəm VAR, inandırıcıdır və YANLIŞDIR. «Oxuna bilmədi» ilə
/// «konflikt yoxdur» eyni göründüyü üçün qüsur yalnız jurnalın dibində qalırdı.
/// </para>
///
/// <para>
/// <b>Niyə sxem faylına baxılır, canlı bazaya yox:</b> <c>00-base-schema.sql</c> repodadır
/// və hər quraşdırmanın mənbəyidir, yəni bu qapı CI-də — bazasız — işləyir.
/// </para>
/// </summary>
public class TelemetrySqlMatchesTheSchemaTests
{
    /// <summary>Hər sorğu: hansı cədvələ baxır və hansı vaxt sütununu işlədir.</summary>
    public static TheoryData<string, string, string> Queries() => new()
    {
        { "ConflictsSql", "sync_conflicts",     SupabaseTelemetryMetricsSource.ConflictsSql },
        { "DauSql",       "attendance_records", SupabaseTelemetryMetricsSource.DauSql },
        { "FinesSql",     "fines",              SupabaseTelemetryMetricsSource.FinesSql },
        { "CrashCountSql", "crash_reports",     SupabaseTelemetryMetricsSource.CrashCountSql },
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public void Every_time_column_the_query_filters_on_exists_in_the_schema(
        string name, string table, string sql)
    {
        var columns = ColumnsOf(table);

        Assert.True(columns.Count > 0,
            $"`{table}` cədvəli sxem faylında tapılmadı — axtarış sınmış ola bilər.");

        // Sorğudakı `<ad> >= @start` naxışı: süzgəcin dayandığı sütun.
        var used = Regex.Matches(sql, @"(?<col>\w+)\s*>=\s*@start")
            .Select(m => m.Groups["col"].Value)
            .Distinct()
            .ToList();

        Assert.True(used.Count > 0, $"{name}: vaxt süzgəci tapılmadı — naxış sınmış ola bilər.");

        foreach (var column in used)
        {
            Assert.True(columns.Contains(column),
                $"{name}: `{table}.{column}` sxemdə YOXDUR. Mövcud sütunlar: "
                + string.Join(", ", columns.OrderBy(c => c, StringComparer.Ordinal)));
        }
    }

    /// <summary>
    /// <c>CREATE TABLE … kompasos.&lt;ad&gt; ( … );</c> blokundan sütun adlarını çıxarır.
    /// Sadə oxu kifayətdir: bizə yalnız «bu ad mövcuddurmu» lazımdır.
    /// </summary>
    private static HashSet<string> ColumnsOf(string table)
    {
        var sql = File.ReadAllText(
            Path.Combine(TestPaths.RepoRoot, "installer", "migrations", "00-base-schema.sql"));

        var block = Regex.Match(
            sql,
            @"CREATE\s+TABLE[^;]*?\bkompasos\." + Regex.Escape(table) + @"\s*\((?<body>.*?)\n\s*\);",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        var found = new HashSet<string>(StringComparer.Ordinal);
        if (!block.Success) return found;

        foreach (var line in block.Groups["body"].Value.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal)) continue;

            // Cədvəl-səviyyəli məhdudiyyətlər sütun deyil.
            if (Regex.IsMatch(trimmed, @"^(CONSTRAINT|PRIMARY|FOREIGN|UNIQUE|CHECK|EXCLUDE)\b",
                              RegexOptions.IgnoreCase)) continue;

            var column = Regex.Match(trimmed, @"^(?<c>\w+)\s");
            if (column.Success) found.Add(column.Groups["c"].Value);
        }

        return found;
    }
}
