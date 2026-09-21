using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SQL SƏTİRLƏRİNDƏ QOŞA APOSTROF — «səhər check-in heç vaxt işləmirdi».
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseAttendanceStore.CreatePendingAsync</c>-də
/// <c>interval ''1 day''</c> yazılmışdı. C# VERBATIM sətrində (<c>@"…"</c>) <c>''</c>
/// iki AYRICA apostrofdur — PL/pgSQL gövdəsindəki kimi qaçırılmış tək apostrof DEYİL.
/// Postgres-ə gedən mətn <c>interval '' 1 day ''</c> olurdu:
/// <c>42601: syntax error at or near "1"</c>.
/// </para>
///
/// <para>
/// <b>Niyə bu qədər ağır:</b> həmin sorğu <c>attendance_records</c> sətrini AÇAN yeganə
/// yerdir. Yəni davamiyyət heç vaxt qeydə alınmırdı və ondan asılı hər şey — gündəlik
/// tabel, gecikmə cəriməsi, qayıdış təsdiqi, növbə hesabatı — girişsiz qalırdı. Qüsur
/// SÜKUTLU deyildi (jurnalda istisna vardı), lakin ekranda yalnız ümumi «check-in
/// alınmadı» mətni görünürdü, ona görə səbəb uzun müddət nəzərdən qaçdı.
/// </para>
///
/// <para>
/// <b>Niyə mətn-yoxlaması:</b> qüsur yalnız REAL Postgres sorğusunda üzə çıxır; vahid
/// testlərdə SQL heç vaxt icra olunmur. Naxış isə mətn qatında birmənalıdır — C#
/// sətrində <c>''</c>-dan sonra hərf və ya rəqəm gəlirsə, orada məzmun qoşa apostrofa
/// bükülüb və bu, həmişə səhvdir. Boş sətir (<c>COALESCE(x, '')</c>) bu naxışa
/// DÜŞMÜR, çünki ardınca <c>)</c> və ya <c>,</c> gəlir.
/// </para>
/// </summary>
public sealed class SqlVerbatimQuotingTests
{
    /// <summary>
    /// <c>''</c> + hərf/rəqəm — yəni məzmun qoşa apostrofa bükülüb.
    /// Qanuni boş sətir bu naxışa düşmür.
    /// </summary>
    private static readonly Regex DoubledQuoteWrapsContent = new(@"''[A-Za-z0-9]", RegexOptions.Compiled);

    [Fact]
    public void No_csharp_sql_string_wraps_content_in_doubled_apostrophes()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories))
        {
            // Generasiya olunmuş çıxış qovluqları mənbə deyil.
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;

            var lines = File.ReadAllLines(file, Encoding.UTF8);
            for (var i = 0; i < lines.Length; i++)
            {
                // ŞƏRHLƏR KƏNARDA: bu qüsurun izahı qüsurun ÖZÜNÜ sitat gətirir
                // («`interval ''1 day''` yazılmışdı»). Şərhə baxan qapı sənədi cəzalandırar.
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)
                    || trimmed.StartsWith("--", StringComparison.Ordinal)
                    || trimmed.StartsWith("*", StringComparison.Ordinal))
                    continue;

                if (DoubledQuoteWrapsContent.IsMatch(lines[i]))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}  {trimmed}");
            }
        }

        Assert.True(offenders.Count == 0,
            "C# sətrində məzmun qoşa apostrofa bükülüb — Postgres bunu boş sətir + mətn kimi "
            + "oxuyur və `42601 syntax error` verir. Tək apostrof işlədin:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Konkret sətir — düzəliş geri qayıtsa bu test ADI ilə səbəbi deyir.
    /// Yuxarıdakı ümumi qapı onu onsuz da tutur; bu isə «nə sınmışdı» izini saxlayır.
    /// </summary>
    [Fact]
    public void The_overnight_shift_interval_uses_a_single_apostrophe()
    {
        var sql = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.Infrastructure", "Database",
                "SupabaseAttendanceStores.cs"),
            Encoding.UTF8);

        Assert.Contains("interval '1 day'", sql, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
