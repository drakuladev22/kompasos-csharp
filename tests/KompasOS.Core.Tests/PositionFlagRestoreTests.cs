using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SAXLANMIŞ İCAZƏLƏRİN BƏRPASI — «ROOT SIFIR İCAZƏ İLƏ YÜKLƏNİRDİ».
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabasePositionRepository.LoadFlagsAsync</c> bazadan oxuduğu hər
/// flag üçün <see cref="Position.Grant"/> çağırırdı və aktor kimi sintetik Root verirdi.
/// <c>Grant</c> isə Strict Hierarchy Guard-ı tətbiq edir — aktor hədəfdən <b>ciddi yuxarı</b>
/// olmalıdır. ROOT vəzifəsi yüklənəndə aktor da Root, hədəf də Root olur; bərabər pillə
/// <c>false</c> qaytarır, yəni HƏR flag rədd edilirdi.
/// </para>
///
/// <para>
/// Nəticə: Root vəzifəsi yaddaşa <b>sıfır icazə</b> ilə düşürdü. Proqram çökmürdü —
/// jurnalda onlarla «Flag bərpası bloklandı: … → ROOT» sətri qalırdı, sahibkar isə öz
/// sistemində icazəsiz olurdu. Qüsur canlı jurnalda 19+ dəfə təkrarlanmış halda tapıldı.
/// </para>
///
/// <para>
/// <b>Kök səhv konseptualdır:</b> yükləmə VERMƏK deyil. Aktor qapıları («kim kimə verə
/// bilər») yalnız yeni qərar anında mənalıdır; saxlanmış sətir artıq baş vermiş faktdır.
/// </para>
/// </summary>
public class PositionFlagRestoreTests
{
    /// <summary>
    /// ƏSAS HAL — Root öz icazələrini bərpa edə bilir. Əvvəl bu, iyerarxiya qapısında
    /// dayanırdı və məhz bu testin yoxluğu qüsurun aylarla qalmasına imkan vermişdi.
    /// </summary>
    [Fact]
    public void Root_restores_its_own_stored_flags()
    {
        var root = Position.CreateSystemRole(SystemRole.Root);

        foreach (var p in PermissionCatalog.All.Where(d => d.DefaultRoles.Contains(SystemRole.Root)))
            root.RestoreGrantedFlag(p.Permission);

        var expected = PermissionCatalog.All.Count(d => d.DefaultRoles.Contains(SystemRole.Root));
        Assert.Equal(expected, root.GrantedFlags.Count);
        Assert.True(root.HasFlag(Permission.CanRevokeSessions));
        Assert.True(root.HasFlag(Permission.CanSwitchDb));
    }

    /// <summary>
    /// <b>Qüsurun birbaşa təkrarı:</b> `Grant` ilə Root-un ÖZ vəzifəsinə flag qoymaq
    /// iyerarxiya qapısında dayanır. Bu davranış DOĞRUDUR (Root öz-özünə yeni icazə
    /// verməməlidir) — səhv o idi ki, YÜKLƏMƏ yolu məhz bu API-dən keçirdi.
    /// </summary>
    [Fact]
    public void Granting_root_from_a_root_actor_is_still_refused()
    {
        var target = Position.CreateSystemRole(SystemRole.Root);
        var actor = Position.CreateSystemRole(SystemRole.Root);

        Assert.Throws<UnauthorizedAccessException>(
            () => target.Grant(actor, Guid.NewGuid(), Guid.NewGuid(), Permission.CanRevokeSessions));
    }

    /// <summary>Hər sistem rolu öz defolt dəstini tam bərpa edə bilir — yalnız Root deyil.</summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    [InlineData(SystemRole.Seller)]
    public void Every_system_role_restores_its_full_default_set(SystemRole role)
    {
        var position = Position.CreateSystemRole(role);
        var defaults = PermissionCatalog.All.Where(d => d.DefaultRoles.Contains(role)).ToList();

        foreach (var d in defaults)
            position.RestoreGrantedFlag(d.Permission);

        Assert.Equal(defaults.Count, position.GrantedFlags.Count);
    }

    // ─────────── DB dreyfinə qarşı qalxan QALIR ───────────

    /// <summary>
    /// Bərpa hər şeyi qəbul etmir: rolun ÖZÜNƏ xas invariantlar qüvvədədir. Bazada
    /// satıcıya anti-fraud flag düşsəydi, bərpa onu SÜKUTLA qəbul etməməlidir — əks halda
    /// vəzifə ayrılığı DB dreyfi ilə yan keçilərdi.
    /// </summary>
    [Fact]
    public void Restoring_an_anti_fraud_flag_onto_a_store_tier_role_is_refused()
    {
        var seller = Position.CreateSystemRole(SystemRole.Seller);

        Assert.Throws<UnauthorizedAccessException>(
            () => seller.RestoreGrantedFlag(Permission.CanApproveDualControlOverride));
    }

    /// <summary>Kamera-only flag kamera olmayan rola bərpa edilmir.</summary>
    [Fact]
    public void Restoring_a_camera_only_flag_onto_a_non_camera_role_is_refused()
    {
        var admin = Position.CreateSystemRole(SystemRole.Admin);

        Assert.Throws<UnauthorizedAccessException>(
            () => admin.RestoreGrantedFlag(Permission.CanVerifyReturns));
    }

    /// <summary>
    /// Kamera rolu cüt nəzarət təsdiqini bərpa edə bilmir — operator öz override-ını özü
    /// təsdiqləyərdi (SEC-001).
    /// </summary>
    [Fact]
    public void Restoring_dual_control_onto_a_camera_role_is_refused()
    {
        var operatorRole = Position.CreateSystemRole(SystemRole.CameraOperator);

        Assert.Throws<UnauthorizedAccessException>(
            () => operatorRole.RestoreGrantedFlag(Permission.CanApproveDualControlOverride));
    }

    /// <summary>
    /// <b>QAPI:</b> anbar yükləmə yolunda <c>Grant(</c> çağırmır. Kimsə onu geri qaytarsa,
    /// Root yenidən sıfır icazə ilə yüklənər və bu, yalnız canlı jurnalda görünərdi.
    /// </summary>
    [Fact]
    public void The_repository_load_path_does_not_call_Grant()
    {
        var source = System.IO.File.ReadAllText(
            System.IO.Path.Combine(
                RepoRoot(), "src", "KompasOS.Infrastructure", "Database", "SupabasePositionRepository.cs"),
            System.Text.Encoding.UTF8);

        // Şərhlər çıxarılır: faylın izahatı qüsuru danışır və orada `Grant` adı keçir.
        var code = System.Text.RegularExpressions.Regex.Replace(source, @"//[^\r\n]*", string.Empty);

        Assert.DoesNotContain(".Grant(", code, StringComparison.Ordinal);
        Assert.Contains(".RestoreGrantedFlag(", code, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "src", "KompasOS.Core")))
            dir = System.IO.Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
