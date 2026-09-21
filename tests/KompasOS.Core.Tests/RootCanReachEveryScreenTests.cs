using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SİSTEM SAHİBİNİN (ROOT) GÖRƏ BİLMƏDİYİ EKRAN QALMIR.
///
/// <para>
/// <b>Nə sınmışdı (QA rol gəzintisində ölçüldü, 2026-09-21).</b> Root 69 marşrutdan
/// 66-sını görürdü. Üç ekran — «Cərimə ver», «Qayıdış Təsdiqi», «Gəliş Təsdiq Növbəsi» —
/// sahibə bağlı idi: marşrut qapıları <c>can_issue_fines</c> / <c>can_verify_returns</c>
/// tələb edir, «yalnız kamera-tipli rol» qaydası isə Root-u da tuturdu.
/// </para>
///
/// <para>
/// <b>Qadağanın SƏRHƏDİ dəyişdi, ÖZÜ yox.</b> Sənədləşdirilmiş zəmanət (CLAUDE.md §5)
/// belədir: anti-fraud flag <b>Mağaza Meneceri / Satıcı</b> rolunda ola bilməz. Bu test
/// həmin sərhədi hər iki tərəfdən bağlayır: Root KEÇİR, mağaza-pilləli rollar KEÇMİR.
/// </para>
///
/// <para>
/// Qayda İKİ yerdədir (CLAUDE.md §5): burada kod tərəfi yoxlanılır, DB tərəfi isə
/// <c>021-root-sees-every-screen.sql</c>-dəki <c>enforce_anti_fraud_segregation</c>
/// funksiyasındadır. Biri dəyişəndə digəri də dəyişməlidir.
/// </para>
/// </summary>
public class RootCanReachEveryScreenTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Target = Guid.NewGuid();

    /// <summary>Üç ekranın qapısındakı flag-lər + dual-control təsdiqi.</summary>
    public static TheoryData<Permission> OwnerFlags() => new()
    {
        Permission.CanIssueFines,
        Permission.CanVerifyReturns,
        Permission.CanOverrideReturnTime,
        Permission.CanApproveDualControlOverride,
    };

    /// <summary>
    /// Rol obyekti flag-i QƏBUL ETMƏLİDİR — sahibin ekranı bundan asılıdır.
    ///
    /// <para>
    /// <b>Niyə `CanGrant` ilə yoxlanmır:</b> Root-un Root-a flag VERMƏSİ onsuz da
    /// mümkün deyil — «Strict Hierarchy Guard» bərabər rola təsiri bloklayır
    /// (<c>actor &lt; target</c>), və bu, AYRI bir zəmanətdir. Root flag-ləri qrant
    /// yolu ilə deyil, DEFOLT dəstlə alır; onları rol obyektinə yükləyən isə
    /// <c>RestoreGrantedFlag</c>-dır. Sınsaydı, sahib bazadan yüklənərkən istisna
    /// alıb proqrama ümumiyyətlə girə bilməzdi.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(OwnerFlags))]
    public void The_root_position_accepts_the_flags_those_screens_require(Permission permission)
    {
        var root = new Position(
            Guid.NewGuid(), "ROOT", "Root", SystemRole.Root, tenantId: null, isSystem: true);

        root.RestoreGrantedFlag(permission);

        Assert.Contains(permission, root.GrantedFlags);
    }

    /// <summary>
    /// Kamera qaydası Root-u ARTIQ TUTMUR. Rədd səbəbi yalnız iyerarxiya ola bilər —
    /// «CameraOnly» qayıtsa, istisna dörd yerin birində unudulub deməkdir.
    /// </summary>
    [Theory]
    [MemberData(nameof(OwnerFlags))]
    public void The_camera_rule_no_longer_blocks_root(Permission permission)
    {
        var decision = PermissionGuard.CanGrant(
            SystemRole.Root, Actor, SystemRole.Root, Target, permission);

        Assert.NotEqual("CameraOnly", decision.ReasonCode);
    }

    [Theory]
    [MemberData(nameof(OwnerFlags))]
    public void The_defaults_give_root_those_flags(Permission permission)
        => Assert.Contains(permission, PermissionCatalog.DefaultsByRole[SystemRole.Root]);

    /// <summary>
    /// ZƏMANƏTİN ÖZÜ TOXUNULMAZDIR: mağaza-pilləli rollar hər anti-fraud flag-dən
    /// kənardadır. Root istisnası bu qapını genişləndirməməlidir.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.Seller)]
    public void Store_tier_roles_still_cannot_hold_any_anti_fraud_flag(SystemRole target)
    {
        foreach (var permission in PermissionCatalog.AntiFraudPermissions)
        {
            var decision = PermissionGuard.CanGrant(
                SystemRole.Root, Actor, target, Target, permission);

            Assert.False(decision.IsAllowed,
                $"«{permission}» {target} rolunda ola bilməz — vəzifə ayrılığı pozulub.");
        }
    }

    /// <summary>
    /// Kamera-only flag hələ də CEO/Admin/HR-a verilmir — istisna YALNIZ Root üçündür.
    /// Geniş tətbiq ayrılığı mənasız edərdi.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    public void The_exception_is_for_root_only(SystemRole target)
    {
        var decision = PermissionGuard.CanGrant(
            SystemRole.Root, Actor, target, Target, Permission.CanVerifyReturns);

        Assert.False(decision.IsAllowed);
        Assert.Equal("CameraOnly", decision.ReasonCode);
    }

    /// <summary>
    /// SEC-001 dəyişmir: kamera-tipli rol dual-control təsdiqini daşıya bilməz.
    /// </summary>
    [Fact]
    public void A_camera_role_still_cannot_hold_dual_control_approval()
    {
        var decision = PermissionGuard.CanGrant(
            SystemRole.Root, Actor, SystemRole.CameraOperator, Target,
            Permission.CanApproveDualControlOverride);

        Assert.False(decision.IsAllowed);
        Assert.Equal("DualControlSelfApproval", decision.ReasonCode);
    }
}
