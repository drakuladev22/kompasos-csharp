using System;
using System.IO;
using System.Text;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// PAKETLƏMƏ — «heç nə dəyişməyib» qüsurunun ƏSL səbəbi.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>build-setup.ps1</c> proqramı <c>-o dist\KompasOS</c> ilə
/// publish edirdi, <c>KompasOS.iss</c> isə paketi csproj-un DEFOLT publish qovluğundan
/// (<c>src\KompasOS.UI\bin\Release\...\publish</c>) yığırdı. İki fayl da öz şərhində
/// «tək mənbə» olduğunu iddia edirdi, amma fərqli qovluqlara işarə edirdilər.
/// </para>
///
/// <para>
/// Ölçüldü (2026-09-21):
/// <code>
///   bin\...\publish\KompasOS.UI.exe   08:58:57   238B6EF9…   ← KÖHNƏ
///   dist\KompasOS\KompasOS.UI.exe     13:24:08   3AC5B9DC…   ← təzə build
/// </code>
/// Setup.exe birincini bükürdü. Yəni bütün günün düzəlişləri paketdə YOX idi və
/// quraşdıran istifadəçi haqlı olaraq «heç nə dəyişməyib» deyirdi. Qüsur SÜKUTLU idi:
/// ISCC mövcud faylı tapıb uğurla paketləyir, exit kodu 0 qaytarırdı. Əlamət isə
/// Setup.exe-nin SHA256-sının iki ardıcıl buraxılışda EYNİ qalması idi.
/// </para>
///
/// <para>
/// <b>Niyə mətn-yoxlaması:</b> real paketi qurmaq ~4 dəqiqə və 264 MB-dır — CI-də hər
/// dəfə qaçırmaq olmaz. Tutulan şey isə konfiqurasiya sürüşməsidir, yəni mətn qatında
/// tam görünür: iki fayl EYNİ dəyişəni işlətməlidir.
/// </para>
/// </summary>
public sealed class InstallerPackagesTheFreshBuildTests
{
    /// <summary>
    /// <b>ƏSAS QAPI:</b> paketin mənbəyi sabit yol DEYİL, çağırandan gələn dəyişəndir.
    /// Sabit yol qayıtsa, skriptin publish qovluğu ilə yenidən ayrıla bilər.
    /// </summary>
    [Fact]
    public void The_installer_takes_its_payload_folder_from_the_build_script()
    {
        var iss = Read("installer", "KompasOS.iss");
        Assert.Contains("Source: \"{#PublishDir}\\*\"", iss, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Source: \"..\\src\\KompasOS.UI\\bin\\", iss, StringComparison.Ordinal);
    }

    /// <summary>Dəyişən təyin olunmasa IDE-dən kompilyasiya partlamasın — fallback var.</summary>
    [Fact]
    public void The_installer_still_compiles_standalone_through_a_fallback()
    {
        var iss = Read("installer", "KompasOS.iss");
        Assert.Contains("#ifndef PublishDir", iss, StringComparison.Ordinal);
        Assert.Contains("#define PublishDir", iss, StringComparison.Ordinal);
    }

    /// <summary>Skript həmin dəyişəni HƏQİQƏTƏN ötürür — yoxsa yalnız fallback işləyər.</summary>
    [Fact]
    public void The_build_script_passes_its_publish_folder_to_the_compiler()
    {
        var ps1 = Read("installer", "build-setup.ps1");
        Assert.Contains("/DPublishDir=$AppDir", ps1, StringComparison.Ordinal);
        Assert.Contains("-o $AppDir", ps1, StringComparison.Ordinal);
    }

    /// <summary>
    /// Vaxt qapısı: Setup.exe publish edilmiş <c>.exe</c>-dən köhnə ola bilməz.
    /// Bu, sürüşmə başqa yolla qayıtsa belə (məsələn publish uğursuz olub köhnə
    /// qovluq qalsa) həmin sükutlu halı buraxmır.
    /// </summary>
    [Fact]
    public void The_build_script_refuses_a_package_older_than_the_binary()
    {
        var ps1 = Read("installer", "build-setup.ps1");
        Assert.Contains("$setup.LastWriteTime -lt", ps1, StringComparison.Ordinal);
        Assert.Contains("KÖHNƏDİR", ps1, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts)
    {
        var full = Path.Combine(RepoRoot(), Path.Combine(parts));
        return File.ReadAllText(full, Encoding.UTF8);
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
