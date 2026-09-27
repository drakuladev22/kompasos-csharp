using System;
using System.IO;
using System.Linq;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// `--seed-root` REGRESİYA SİPƏRİ (2026-09-05).
///
/// <para>
/// <b>Üç qüsur düzəldildi və üçü də sükutlu idi</b> — proses «UĞUR» yazıb bitirdi,
/// nəticə isə istifadəyə yararsız Root hesabı oldu:
/// </para>
/// <list type="number">
/// <item><b>ROLSUZ Root.</b> Rejim `employees` sütunlarını `information_schema`-dan kəşf edib
/// rolu `role`/`role_code`/`system_role`/`position` sütunlarına yazmağa çalışırdı. Canlı
/// sxemdə belə sütun yoxdur — rol `position_id` → `kompasos.positions.code` üzərindən gedir.
/// Sütun tapılmayanda kod onu SÜKUTLA atlayırdı, yəni `position_id` heç vaxt yazılmırdı:
/// açılışdakı ROOT/CEO sayğacı hesabı saymırdı, Kiosk isə onu `COALESCE(..., 'SELLER')`
/// ilə SATICI göstərirdi.</item>
/// <item><b>PAROLSUZ Root.</b> Yalnız `pin_hash` yazılırdı. Login ekranı isə YALNIZ
/// username+parol qəbul edir (`LoginView.xaml`; PIN yalnız «Şəxsi kabinet»in fasilə axını üçündür) —
/// yəni yaradılan Root heç bir ekrandan daxil ola bilmirdi.</item>
/// <item><b>Username uyğunsuzluğu.</b> `KOMPASOS_SEED_ROOT_USERNAME` yalnız mövcudluq
/// YOXLAMASINDA işlədilirdi, INSERT isə adı `"root"` kimi hardcode edirdi.</item>
/// </list>
///
/// <para>
/// <b>Testlərin ölçdüyü şey:</b> rejim öz SQL-ini YENİDƏN İXTİRA ETMİR, `--provision-tenant`
/// ilə eyni sabitləri və eyni INSERT köməkçisini paylaşır. Bu, iki yolun gələcəkdə
/// bir-birindən ayrılmasının qarşısını alır — qüsurun ilk səbəbi məhz o ayrılıq idi.
/// </para>
/// </summary>
public class SeedRootSchemaContractTests
{
    // ── #1: rol `position_id` ilə təyin olunur, uydurma sütunlarla yox ────────

    [Fact]
    public void SeedRoot_ResolvesRoleThroughPositionId_NotPhantomEmployeeColumns()
    {
        var body = SeedRootBody();

        Assert.Contains("SelectPositionIdByCodeSql", body);
        Assert.Contains("position_id", body);

        // Sxemdə OLMAYAN sütunlar — bunlara qayıdış qüsurun özüdür.
        foreach (var phantom in new[] { "role_code", "system_role", "\"role\"", "full_name" })
            Assert.DoesNotContain(phantom, body);
    }

    [Fact]
    public void SeedRoot_RefusesToCreateRolelessEmployee_WhenRootPositionMissing()
    {
        // Fail-closed: position tapılmasa YAZMIRIQ. Fail-open davranış tam olaraq
        // «sükutla SATICI kimi görünən Root» nəticəsini verirdi.
        var body = SeedRootBody();
        Assert.Contains("code='ROOT' sətri tapılmadı", body);
        Assert.Contains("fail-closed", body, StringComparison.OrdinalIgnoreCase);
    }

    // ── #2: Login üçün parol yazıla bilir ────────────────────────────────────

    [Fact]
    public void SeedRoot_SupportsLoginPassword_BecauseLoginScreenTakesNoPin()
    {
        var body = SeedRootBody();
        Assert.Contains("KOMPASOS_SEED_ROOT_PASSWORD", body);
        Assert.Contains("passwordHash", body);
    }

    [Fact]
    public void SeedRoot_PreservesExistingPassword_WhenOnlyPinIsRotated()
    {
        // Parol verilmədən PIN yeniləmək işləyən Login-i SÖNDÜRMƏMƏLİDİR.
        var body = SeedRootBody();
        Assert.Contains("COALESCE(@pw, password_hash)", body);
    }

    [Fact]
    public void ProvisionTenant_AlsoWritesRootPassword_NotLiteralNull()
    {
        // Provisioning yolunda da eyni boşluq var idi: Root `null` parol ilə yaradılırdı.
        var body = MethodBody("RunProvisionTenantMode");
        Assert.Contains("KOMPASOS_PROVISION_ROOT_PASSWORD", body);
        Assert.Contains("rootPwHash", body);
        Assert.DoesNotContain("\"root\", null, rootPinHash", body);
    }

    // ── #3: username həm yoxlamada, həm yazıda EYNİ olmalıdır ────────────────

    [Fact]
    public void SeedRoot_UsesTheConfiguredUsername_ForBothLookupAndInsert()
    {
        var body = SeedRootBody();

        // Defolt təyinat qalır, lakin INSERT arqumenti hardcode `"root"` OLMAMALIDIR.
        Assert.Contains("KOMPASOS_SEED_ROOT_USERNAME", body);
        Assert.DoesNotContain(", \"root\", passwordHash", body);
        Assert.DoesNotContain(", \"root\", null,", body);
        Assert.Contains("username, passwordHash, pinHash", body);
    }

    // ── Ortaq müqavilə: iki yol eyni INSERT köməkçisindən keçir ──────────────

    [Fact]
    public void BothSeedingPaths_ShareTheSameEmployeeInsertHelper()
    {
        Assert.Contains("InsertEmployeeAsync", SeedRootBody());
        Assert.Contains("InsertEmployeeAsync", MethodBody("RunProvisionTenantMode"));
    }

    // ── Köməkçilər ──────────────────────────────────────────────────────────

    private static string SeedRootBody() => MethodBody("RunSeedRootMode");

    /// <summary>
    /// <c>App.xaml.cs</c>-dən verilmiş metodun gövdəsini kəsir: imzadan növbəti
    /// <c>private static</c> üzvünə qədər. Metodları AYRI-AYRI oxumaq vacibdir —
    /// `--provision-tenant` öz kontekstində `"root"` sətrini legitim işlədir və
    /// bütöv faylda axtarış yanlış nəticə verərdi.
    /// </summary>
    private static string MethodBody(string methodName)
    {
        var source = File.ReadAllText(AppSourcePath());
        var signature = methodName + "(string configPath)";
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"`{signature}` App.xaml.cs-də tapılmadı — metod adı dəyişib?");

        var next = source.IndexOf("\n    private static ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    private static string AppSourcePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);

        Assert.NotNull(dir);
        var path = Path.Combine(dir!, "src", "KompasOS.UI", "App.xaml.cs");
        Assert.True(File.Exists(path), $"App.xaml.cs tapılmadı: {path}");
        return path;
    }
}
