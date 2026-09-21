using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SİSTEM AUDİT YAZISININ AKTORU <c>null</c>-dur, <c>Guid.Empty</c> DEYİL.
///
/// <para>
/// <b>Nə sınmışdı (iki dəfə).</b> <c>audit_logs.actor_id</c> sütununda
/// <c>employees(id)</c> üzərinə xarici açar var. <c>Guid.Empty</c>-li işçi YOXDUR, ona
/// görə belə hər yazı <c>23503 foreign key violation</c> ilə dayanır. Audit yazısı isə
/// istisna UDMUR (qəsdən, CLAUDE.md §5) — nəticədə pozuntu bütün əməliyyatı geri qaytarır.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı.</b> Qüsur ilk dəfə düzəldiləndə YALNIZ xəta yolu dəyişdirilmişdi;
/// eyni faylın UĞUR yolunda <c>Guid.Empty</c> qalmışdı və mühərrik hər 15 dəqiqədə eyni
/// FK izi ilə dayanmağa davam etdi — jurnalda fərq görünmədiyi üçün düzəliş «işləmədi»
/// kimi oxunurdu. Vahid test yalnız çağırdığı yolu görür; qayda isə BÜTÜN çağırış
/// yerlərinə aiddir.
/// </para>
///
/// <para>
/// <b>Sistem əməliyyatı NULL ilə ifadə olunur</b> — sütun onsuz da NULL qəbul edir və
/// «insan aktoru yoxdur» məhz bu deməkdir (bax <c>SupabaseAuditLog</c> başlığı).
/// </para>
/// </summary>
public class SystemAuditWritesUseNullActorTests
{
    /// <summary>
    /// <c>WriteAsync(...)</c> çağırışının aktor arqumenti kimi <c>Guid.Empty</c>.
    /// Çağırış bir neçə sətrə yayıla bildiyi üçün naxış <c>Singleline</c>-dır; araya
    /// başqa çağırışın girməməsi üçün <c>WriteAsync</c> ilə <c>Guid.Empty</c> arasında
    /// nöqtəli vergül OLMAMALIDIR.
    /// </summary>
    private static readonly Regex AuditWriteWithEmptyActor = new(
        @"_audit\s*\.\s*WriteAsync\s*\([^;]*?\bGuid\.Empty\b",
        RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void No_audit_write_passes_an_empty_guid_as_the_actor()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var file in SourceFiles())
        {
            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));
            scanned++;

            foreach (Match m in AuditWriteWithEmptyActor.Matches(text))
                offenders.Add($"{Path.GetFileName(file)}:{LineOf(text, m.Index)}");
        }

        Assert.True(offenders.Count == 0,
            "Audit yazısına aktor kimi `Guid.Empty` ötürülür. Belə işçi olmadığı üçün "
            + "`audit_logs_actor_id_fkey` pozulur və audit istisna udmadığından BÜTÜN "
            + "əməliyyat geri qayıdır. Sistem əməliyyatının aktoru `null`-dur:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));

        // DÖŞƏMƏ: skan sınıb sıfır fayl oxumamalıdır.
        Assert.True(scanned >= 50, $"Yalnız {scanned} fayl oxundu — axtarış sınmış ola bilər.");
    }

    private static IEnumerable<string> SourceFiles()
    {
        foreach (var project in new[] { "KompasOS.Core", "KompasOS.Infrastructure" })
        {
            var root = Path.Combine(SrcRoot(), project);
            if (!Directory.Exists(root)) continue;

            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                // Generasiya olunmuş fayllar bizim qaydamıza tabe deyil.
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    continue;
                yield return file;
            }
        }
    }

    /// <summary>
    /// Şərhlər ÇIXARILIR — əks halda test öz izahını tutur: bu qaydanın niyə mövcud
    /// olduğunu izah edən şərhlərdə `Guid.Empty` sözü mütləq keçir.
    /// </summary>
    private static string StripComments(string source)
    {
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(source, @"//[^\n]*", string.Empty);
    }

    private static int LineOf(string text, int index) => text.Take(index).Count(c => c == '\n') + 1;

    private static string SrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.Core")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }
}
