using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// AUDİT AKTORU HƏMİŞƏ İNSANDIR — mağaza/cərimə/sənəd id-si DEYİL.
///
/// <para>
/// <b>Nə sınmışdı (QA rollararası ötürmə testində tapıldı, 2026-09-21).</b>
/// <c>StoreManagementUseCase</c> audit sətrinə aktor kimi MAĞAZANIN id-sini ötürürdü.
/// <c>audit_logs.actor_id</c> sütununda <c>employees(id)</c> üzərinə xarici açar var —
/// mağaza id-si orada tapılmır və hər çağırış <c>23503</c> ilə dayanırdı.
/// </para>
///
/// <para>
/// Audit yazısı istisna UDMUR (qəsdən, CLAUDE.md §5), ona görə pozuntu bütün əməliyyatı
/// geri qaytarırdı: <b>CEO yeni filial aça bilmirdi</b>, filialın redaktəsi və
/// deaktivasiyası da işləmirdi — «Filial Reyestri» ekranının hər üç yazma yolu ölü idi.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı:</b> bu, tip sistemi ilə tutulmur — hər ikisi <c>Guid</c>-dir.
/// Kompilyator susur, test isə yalnız çağırdığı yolu görür. Qayda BÜTÜN çağırış
/// yerlərinə aiddir, ona görə qapı da bütün faylları oxuyur.
/// </para>
/// </summary>
public class AuditActorIsAlwaysAPersonTests
{
    /// <summary>
    /// Aktor mövqeyində İŞÇİ OLMAYAN ad. Siyahı ADLARDANDIR, çünki tip eynidir —
    /// fərqi yalnız dəyişənin adı verir.
    /// </summary>
    /// <remarks>
    /// Naxış DƏQİQDİR, joker DEYİL. İlk variantda <c>(store|request|…)[A-Za-z]*Id</c>
    /// yazılmışdı və o, <c>requesterId</c>-ni tutdu — halbuki sorğunu VERƏN insandır.
    /// İndi ad tam üzləşdirilir: <c>requestId</c> obyektdir, <c>requesterId</c> isə yox.
    /// </remarks>
    private static readonly Regex NonPersonActor = new(
        @"_audit\s*\.\s*WriteAsync\s*\(\s*(?:\$?""[^""]*""|[^,()]+)\s*,\s*"
        + @"(?<actor>(?:store|fine|document|device|ticket|webhook|plugin|posting|note|batch)"
        + @"(?:Id\b|\.Id\b))",
        RegexOptions.Compiled);

    [Fact]
    public void No_audit_call_passes_a_non_person_id_as_the_actor()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var file in SourceFiles())
        {
            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));
            scanned++;

            foreach (Match match in NonPersonActor.Matches(text))
            {
                offenders.Add(
                    $"{Path.GetFileName(file)}:{LineOf(text, match.Index)} → aktor «{match.Groups["actor"].Value}»");
            }
        }

        Assert.True(offenders.Count == 0,
            "Audit sətrinə aktor kimi İŞÇİ OLMAYAN id ötürülür. `audit_logs.actor_id` "
            + "`employees(id)`-ə bağlıdır — belə yazı `23503` ilə dayanır və audit istisna "
            + "udmadığı üçün BÜTÜN əməliyyat geri qayıdır. Aktor əməliyyatı APARAN işçidir; "
            + "obyektin id-si mətn hissəsinə yazılır:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));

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
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    continue;
                yield return file;
            }
        }
    }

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
