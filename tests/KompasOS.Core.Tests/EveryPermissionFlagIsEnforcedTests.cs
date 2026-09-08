using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// KATALOQDAKI HƏR İCAZƏ BAYRAĞI YA TƏTBİQ OLUNUR, YA DA SƏBƏBİ YAZILIB (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> bir vaxt <b>on dörd</b> bayraq kataloqda vardı, seed-də rollara
/// paylanırdı və Root panelində göründüyü halda BÜTÜN kod bazasında onlara bir dəfə də
/// baxılmırdı. Yəni administrator icazəni verir/alır və heç nə dəyişmirdi. Bu, ən pis
/// təhlükəsizlik qüsuru növüdür: sistem qorunduğunu GÖSTƏRİR, əslində qorumur.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı:</b> bayrağın «tətbiq olunması» statik təhlil ilə tam sübut oluna
/// bilməz (icazə string açarı ilə də oxuna bilər). Lakin <c>Permission.X</c> istinadının
/// ÜMUMİYYƏTLƏ olmaması qəti dəlildir — kod həmin bayrağı heç bir yolla yoxlaya bilməz.
/// Test məhz bu qəti halı tutur.
/// </para>
///
/// <para>
/// <b>Siyahıya əlavə etmək ucuz olmamalıdır:</b> hər sətir NİYƏ tətbiq olunmadığını və nəyin
/// dəyişməsi lazım gəldiyini yazır. Səbəbsiz sətir bu testi «hər şeyə icazə verən» filtrə
/// çevirərdi.
/// </para>
/// </summary>
public sealed class EveryPermissionFlagIsEnforcedTests
{
    /// <summary>
    /// Hazırda kodda YOXLANMAYAN, lakin bunun səbəbi SƏNƏDLƏŞDİRİLMİŞ bayraqlar.
    /// Hər biri üçün «nə lazımdır» yazılıb — sətir yalnız həmin şərt yerinə yetiriləndə silinir.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DocumentedUnenforcedFlags =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CanManageFaceExemptions"] =
                "Üz nəzarətindən azadetmə axını YOXDUR: `face_control_exemptions` cədvəli sxemdə var, "
                + "lakin nə aqreqat, nə port, nə də use-case yazılıb. Bayraq tətbiq oluna bilməz, "
                + "çünki tətbiq ediləcək əməliyyat mövcud deyil. LAZIMDIR: azadetmə aqreqatı + port + ekran.",

            ["CanManageLicense"] =
                "Lisenziya idarəsi VENDOR tərəfdədir (Master License Panel) və oraya giriş "
                + "`IMasterAuthGuard` + mTLS sertifikatı ilə qorunur — müştəri bazasındakı icazə "
                + "flag-i ilə yox. Müştəri tərəfdə lisenziya YALNIZ OXUNUR (`license_tenants`), "
                + "yazma səthi yoxdur. LAZIMDIR: bayraq ya master aktor modelinə köçürülməli, "
                + "ya da kataloqdan çıxarılmalıdır.",

            ["CanManagePermissions"] =
                "İcazə verilməsi/alınması `PermissionGuard.CanGrant` + hardlock pillələri ilə "
                + "idarə olunur — bu, STRUKTUR zəmanətdir (CLAUDE.md §5) və bayraqla söndürülə "
                + "bilməz. Ayrıca `can_manage_permissions` yoxlaması qapını ZƏİFLƏDƏRDİ: bayraq "
                + "verilən aktor hardlock-u keçmiş kimi görünərdi. LAZIMDIR: qərar — bayraq "
                + "kataloqdan çıxarılsın, yoxsa yalnız EKRAN görünürlüyü üçün işlədilsin.",

            ["CanViewOperatorPerformance"] =
                "Kamera operatorunun performansı üçün MƏNBƏ yoxdur: `face_verification_log` "
                + "yalnız yoxlanılan İŞÇİni saxlayır, qərarı verən operatoru YOX (sütun mövcud "
                + "deyil). Bayrağı «yaxın mənalı» başqa ekrana bağlamaq kataloqu yalançı edərdi. "
                + "LAZIMDIR: `face_verification_log`-a operator atribusiyası sütunu + hesabat.",
        };

    [Fact]
    public void Every_permission_flag_is_referenced_somewhere_in_source()
    {
        var source = LoadProductionSource();

        var unreferenced = PermissionCatalog.All
            .Select(p => p.Permission.ToString())
            .Where(name => !source.Contains($"Permission.{name}", StringComparison.Ordinal))
            .Where(name => !DocumentedUnenforcedFlags.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unreferenced.Count == 0,
            "Bu bayraqlara kod HEÇ BİR YERDƏ baxmır — administrator onları verir/alır və heç nə "
            + "dəyişmir. Ya tətbiq edin, ya da DocumentedUnenforcedFlags-ə SƏBƏBİ ilə yazın:"
            + Environment.NewLine + string.Join(Environment.NewLine, unreferenced));
    }

    /// <summary>
    /// Siyahı ÖLÜ QALMAMALIDIR: bayraq tətbiq olunan kimi sətir silinməlidir, əks halda
    /// siyahı zamanla mənasız «icazə verilmiş istisnalar» yığınına çevrilər.
    /// </summary>
    [Fact]
    public void The_documented_list_has_no_stale_entries()
    {
        var source = LoadProductionSource();

        var stale = DocumentedUnenforcedFlags.Keys
            .Where(name => source.Contains($"Permission.{name}", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "Bu bayraqlar ARTIQ kodda yoxlanılır — sətirləri DocumentedUnenforcedFlags-dən silin:"
            + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    /// <summary>
    /// Bütün istehsalat mənbəyi. <c>PermissionCatalog.cs</c> və <c>Permission.cs</c> QƏSDƏN
    /// XARİC EDİLİR — bayrağın orada elan olunması «tətbiq olunur» demək deyil; onları
    /// saysaydıq test heç vaxt uğursuz olmazdı.
    /// </summary>
    private static string LoadProductionSource()
    {
        var sb = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(SrcRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (name is "PermissionCatalog.cs" or "Permission.cs") continue;
            sb.Append(File.ReadAllText(file, Encoding.UTF8));
        }
        return sb.ToString();
    }

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string SrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.Core")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }
}
