using System;
using System.IO;
using System.Text;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// İŞÇİ KATALOQU SÜTUN AŞKARLAMASINI TƏKRARLAMIR — vahid mənbə `PositionSchemaResolver`.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseEmployeeDirectory</c> eyni məntiqi ÖZÜ yazırdı və
/// siyahısı natamam idi:
/// </para>
/// <code>
/// rol : role_code / role / system_role          ← `code` YOX idi
/// ad  : title / name / display_name             ← `name_az` YOX idi
/// </code>
/// <para>
/// Canlı sxemdə isə məhz <c>code</c> və <c>name_az</c> var. Hər iki axtarış <c>null</c>
/// qaytarırdı və SQL <c>'SELLER'::text</c> sabitinə düşürdü — «İşçi İdarəsi» siyahısında
/// CEO da, HR Admin də, HAMI «Satıcı» görünürdü; vəzifə sütunu isə boş qalırdı.
/// </para>
///
/// <para>
/// <b>Niyə gec tapıldı:</b> login yolu eyni qüsuru DAŞIMIRDI — o,
/// <c>PositionSchemaResolver</c>-dən keçir və orada hər iki fallback var. Yəni giriş
/// düzgün rolla baş verirdi, yalnız SİYAHI səhv göstərirdi. İki paralel implementasiya,
/// biri natamam — səhv məhz aralarındakı fərqdən doğurdu.
/// </para>
///
/// <para>
/// Bu, layihədə təkrarlanan sinifdir: <c>RoleCodeParser</c> da vaxtilə dörd ayrı
/// implementasiyadan bir mənbəyə yığılmışdı. Test həmin yığılmanı KİLİDLƏYİR.
/// </para>
/// </summary>
public sealed class DirectoryUsesSharedSchemaResolverTests
{
    private const string DirectoryFile =
        @"src\KompasOS.Infrastructure\Database\SupabaseEmployeeDirectory.cs";

    [Fact]
    public void Kataloq_vahid_helledicini_isledir()
    {
        // Boşluqlar SİLİNİR: çağırış mənbədə sətirlərə bölünüb yazıla bilər
        // (`PositionSchemaResolver` bir sətirdə, `.GetRole…` növbətidə) — testin
        // formatlaşdırmaya görə sınması yalançı siqnal olardı.
        var src = Collapse(Read());

        Assert.Contains("PositionSchemaResolver.GetRoleColumnExpressionAsync", src, StringComparison.Ordinal);
        Assert.Contains("PositionSchemaResolver.GetPositionNameExpressionAsync", src, StringComparison.Ordinal);
    }

    /// <summary>Bütün boşluq/sətir sonlarını atır — formatdan asılı olmayan müqayisə üçün.</summary>
    private static string Collapse(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) if (!char.IsWhiteSpace(ch)) sb.Append(ch);
        return sb.ToString();
    }

    [Fact]
    public void Kataloq_sutun_axtarisini_OZU_yazmir()
    {
        // Kök sınıq: `positionCols.Contains("role_code") ? … : null` zənciri burada
        // TƏKRARLANIRDI və `code` / `name_az` ondan kənarda qalmışdı.
        var src = Read();

        Assert.DoesNotContain("positionCols.Contains(\"role_code\")", src, StringComparison.Ordinal);
        Assert.DoesNotContain("positionCols.Contains(\"title\")", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Helledici_code_ve_name_az_i_TANIYIR()
    {
        // Vahid mənbənin özü natamam olsaydı, birləşdirmə heç nə həll etməzdi.
        var resolver = File.ReadAllText(
            Path.Combine(RepoRoot(), @"src\KompasOS.Infrastructure\Database\PositionSchemaResolver.cs"),
            Encoding.UTF8);

        Assert.Contains("\"code\"", resolver, StringComparison.Ordinal);
        Assert.Contains("\"name_az\"", resolver, StringComparison.Ordinal);
    }

    [Fact]
    public void Butun_sistem_vezife_kodlari_helledici_zencirinde_var()
    {
        // `00-base-schema.sql` seed-i bu kodları yazır. Həlledici onları tanımasa,
        // hamı yenidən «Satıcı» olar — yəni bu, sxem ilə kodun İKİ YERDƏ saxlanan
        // qaydasıdır (CLAUDE.md §5) və ayrılmamalıdır.
        var seed = File.ReadAllText(
            Path.Combine(RepoRoot(), @"installer\migrations\00-base-schema.sql"), Encoding.UTF8);

        Assert.Contains("INSERT INTO kompasos.positions", seed, StringComparison.Ordinal);
        Assert.Contains("'CEO'", seed, StringComparison.Ordinal);

        // Seed `code` + `name_az` sütunlarını işlədir — həlledicinin tanıdığı adlar.
        Assert.Contains("(tenant_id, code, name_az", seed, StringComparison.Ordinal);
    }

    private static string Read() =>
        File.ReadAllText(Path.Combine(RepoRoot(), DirectoryFile), Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
