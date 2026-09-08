using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// STRUKTUR ZƏMANƏTİ — <b>söhbət logları SİLİNMİR</b>.
///
/// <para>
/// Tapşırığın qırmızı xətti: «ancaq bütün loglar qalmalıdır». Bu, şərhdə yazılan bir söz
/// deyil, yoxlanıla bilən qaydadır: heç bir kod <c>support_messages</c>, <c>support_tickets</c>
/// və ya <c>support_participants</c> sətrini fiziki SİLMƏMƏLİDİR.
/// </para>
///
/// <para>
/// <b>Niyə test lazımdır:</b> bu gün belə bir yol YOXDUR — lakin «yoxdur» vəziyyəti öz-özünü
/// qorumur. Sabah kimsə «köhnə söhbətləri təmizləyək» deyə bir <c>DELETE</c> yazsa, heç bir
/// qapı onu dayandırmazdı və itki geri qaytarıla bilməzdi. Soft-delete
/// (<c>is_deleted</c>) icazəlidir: sətir yerində qalır.
/// </para>
/// </summary>
public class SupportLogIsAppendOnlyTests
{
    private static readonly string[] ProtectedTables =
    {
        "support_messages", "support_tickets", "support_participants",
    };

    /// <summary>
    /// Miqrasiyalarda <c>ON DELETE CASCADE</c> icazəlidir: o, kirayəçi/filial sətri
    /// silinəndə istinad bütövlüyünü saxlayır və TƏTBİQİN söhbəti silməsi demək deyil.
    /// Bu test TƏTBİQ kodunu (C#) yoxlayır.
    /// </summary>
    private static IEnumerable<string> SourceFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Directory
            .EnumerateFiles(Path.Combine(dir!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    [Fact]
    public void Hec_bir_kod_sohbet_setirlerini_FIZIKI_silmir()
    {
        var offenders = new List<string>();

        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            foreach (var table in ProtectedTables)
            {
                // `DELETE FROM kompasos.<cədvəl>` — boşluq/sətir sonu fərq etmir.
                var pattern = @"DELETE\s+FROM\s+kompasos\." + Regex.Escape(table) + @"\b";
                if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
                    offenders.Add($"{Path.GetFileName(file)} → {table}");

                // `TRUNCATE` daha da pisdir — geri qaytarılmır və trigger də işə düşmür.
                var truncate = @"TRUNCATE\s+(TABLE\s+)?kompasos\." + Regex.Escape(table) + @"\b";
                if (Regex.IsMatch(text, truncate, RegexOptions.IgnoreCase))
                    offenders.Add($"{Path.GetFileName(file)} → {table} (TRUNCATE)");
            }
        }

        Assert.True(offenders.Count == 0,
            "Söhbət logu FİZİKİ silinir — «bütün loglar qalmalıdır» qaydası pozulur. "
            + "Gizlətmək lazımdırsa `is_deleted` soft-delete işlədin:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, offenders.Distinct()));
    }
}
