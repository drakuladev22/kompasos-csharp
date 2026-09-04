using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-05 — SEC-001 vəzifə ayrılığının ÜÇ ayrı qaydası.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> C#-da bu üç qayda TƏK bir <c>IsCameraOnly</c> bayrağına
/// sıxışdırılmışdı və nəticədə iki flag-in mənası TAM TƏRSİNƏ düşmüşdü. Ən ağır nəticə:
/// cəriməni YARADAN kamera operatoruna <c>can_publish_fines</c> verilə bilirdi — yəni o,
/// öz yazdığı cəriməni ÖZÜ nəşr edirdi.
/// </para>
///
/// <para>
/// <b>Həqiqətin mənbəyi</b> canlı <c>kompasos.permission_flags</c> cədvəlidir
/// (`schema-snapshot.json`). Aşağıdakı gözləntilər həmin sətirlərdən birbaşa götürülüb:
/// <code>
/// code                                anti  camera_only  excludes_camera
/// can_approve_dual_control_override   true  false        false
/// can_issue_fines                     true  true         false
/// can_override_return_time            true  true         false
/// can_publish_fines                   true  false        true
/// can_resolve_sync_conflicts          true  false        true
/// can_verify_returns                  true  true         false
/// </code>
/// </para>
/// </summary>
public class AntiFraudSegregationTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Target = Guid.NewGuid();

    // ─────────────── metadata canlı baza ilə eynidirmi ───────────────

    [Theory]
    [InlineData(Permission.CanApproveDualControlOverride, true, false, false)]
    [InlineData(Permission.CanIssueFines, true, true, false)]
    [InlineData(Permission.CanOverrideReturnTime, true, true, false)]
    [InlineData(Permission.CanPublishFines, true, false, true)]
    [InlineData(Permission.CanResolveSyncConflicts, true, false, true)]
    [InlineData(Permission.CanVerifyReturns, true, true, false)]
    public void Flag_Metadata_Matches_The_Live_Permission_Flags_Table(
        Permission permission, bool antiFraud, bool cameraOnly, bool excludesCamera)
    {
        var d = PermissionCatalog.ByPermission[permission];
        Assert.Equal(antiFraud, d.IsAntiFraud);
        Assert.Equal(cameraOnly, d.IsCameraOnly);
        Assert.Equal(excludesCamera, d.ExcludesCameraRole);
    }

    /// <summary>Bu altısından başqa heç bir flag anti-fraud olmamalıdır.</summary>
    [Fact]
    public void Exactly_Six_Flags_Are_Anti_Fraud()
    {
        var expected = new[]
        {
            Permission.CanApproveDualControlOverride,
            Permission.CanIssueFines,
            Permission.CanOverrideReturnTime,
            Permission.CanPublishFines,
            Permission.CanResolveSyncConflicts,
            Permission.CanVerifyReturns,
        };
        Assert.Equal(expected.OrderBy(p => p), PermissionCatalog.AntiFraudPermissions.OrderBy(p => p));
    }

    // ─────────────── ƏSAS QAYDA: cərimə yaradan onu nəşr edə bilməz ───────────────

    /// <summary>
    /// SEC-001-in mərkəzi qaydası. Bu test sınsa, cəriməni yazan şəxs onu özü təsdiqləyə
    /// bilir və bütün vəzifə ayrılığı çökür.
    /// </summary>
    [Fact]
    public void Camera_Operator_Cannot_Receive_Publish_Fines()
    {
        var d = PermissionGuard.CanGrant(
            SystemRole.Ceo, Actor, SystemRole.CameraOperator, Target, Permission.CanPublishFines);

        Assert.False(d.IsAllowed);
        Assert.Equal("ExcludesCameraRole", d.ReasonCode);
    }

    /// <summary>Operator öz manual override-ını özü təsdiqləyə bilməz.</summary>
    [Fact]
    public void Camera_Operator_Cannot_Receive_Dual_Control_Approval()
    {
        var d = PermissionGuard.CanGrant(
            SystemRole.Root, Actor, SystemRole.CameraOperator, Target,
            Permission.CanApproveDualControlOverride);

        Assert.False(d.IsAllowed);
        Assert.Equal("DualControlSelfApproval", d.ReasonCode);
    }

    [Fact]
    public void Camera_Operator_Cannot_Receive_Sync_Conflict_Resolution()
    {
        var d = PermissionGuard.CanGrant(
            SystemRole.Ceo, Actor, SystemRole.CameraOperator, Target,
            Permission.CanResolveSyncConflicts);

        Assert.False(d.IsAllowed);
        Assert.Equal("ExcludesCameraRole", d.ReasonCode);
    }

    // ─────────────── «yalnız kamera» tərəfi ───────────────

    /// <summary>
    /// Qayıdış təsdiqi və vaxt override-ı yalnız kamera-tipli rolda ola bilər — HR Admin
    /// və ya CEO onu fərdi override ilə də ala bilməz. Əvvəl bu qapı ÜMUMİYYƏTLƏ yox idi.
    /// </summary>
    [Theory]
    [InlineData(Permission.CanVerifyReturns, SystemRole.HrAdmin)]
    [InlineData(Permission.CanVerifyReturns, SystemRole.Ceo)]
    [InlineData(Permission.CanOverrideReturnTime, SystemRole.HrAdmin)]
    [InlineData(Permission.CanIssueFines, SystemRole.Admin)]
    public void Camera_Only_Flags_Cannot_Go_To_Non_Camera_Roles(Permission permission, SystemRole target)
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, Actor, target, Target, permission);

        Assert.False(d.IsAllowed);
        Assert.Equal("CameraOnly", d.ReasonCode);
    }

    [Fact]
    public void Camera_Only_Flags_Are_Allowed_For_The_Camera_Operator()
    {
        var d = PermissionGuard.CanGrant(
            SystemRole.Root, Actor, SystemRole.CameraOperator, Target, Permission.CanVerifyReturns);

        Assert.True(d.IsAllowed);
    }

    // ─────────────── mağaza-pilləli qadağa (dəyişmədi, yalnız adı) ───────────────

    [Theory]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.Seller)]
    public void No_Anti_Fraud_Flag_Reaches_Store_Tier_Roles(SystemRole target)
    {
        foreach (var permission in PermissionCatalog.AntiFraudPermissions)
        {
            var d = PermissionGuard.CanGrant(SystemRole.Root, Actor, target, Target, permission);
            Assert.False(d.IsAllowed);
            Assert.Equal("AntiFraud", d.ReasonCode);
        }
    }

    // ─────────────── kataloqun öz-özü ilə ziddiyyətsizliyi ───────────────

    /// <summary>
    /// <c>IsCameraOnly</c> və <c>ExcludesCameraRole</c> eyni anda olsaydı, flag heç bir
    /// rola verilə bilməzdi — sükutla ölü flag. Kataloq bunu açılışda rədd etməlidir.
    /// </summary>
    [Fact]
    public void A_Flag_Cannot_Be_Both_Camera_Only_And_Camera_Forbidden()
    {
        var contradictory = new PermissionDescriptor(
            Permission.CanIssueFines, "can_issue_fines", "test",
            HardlockLevel.None, new System.Collections.Generic.HashSet<SystemRole>(),
            IsAntiFraud: true, IsCameraOnly: true, ExcludesCameraRole: true);

        Assert.Throws<InvalidOperationException>(() => contradictory.Validate());
    }

    /// <summary>Kamera-only/qadağan işarəsi anti-fraud olmayan flag-də mənasızdır.</summary>
    [Fact]
    public void Camera_Rules_Require_The_Anti_Fraud_Marker()
    {
        var invalid = new PermissionDescriptor(
            Permission.CanExportReports, "can_export_reports", "test",
            HardlockLevel.None, new System.Collections.Generic.HashSet<SystemRole>(),
            IsAntiFraud: false, IsCameraOnly: true);

        Assert.Throws<InvalidOperationException>(() => invalid.Validate());
    }

    /// <summary>
    /// Defolt rol dəsti flag-in öz qaydasını pozmamalıdır — məhz bu yoxlama
    /// <c>can_resolve_sync_conflicts</c>-in kamera operatoruna defolt verilməsini tutdu.
    /// </summary>
    [Fact]
    public void Default_Roles_Cannot_Violate_The_Flags_Own_Rule()
    {
        var invalid = new PermissionDescriptor(
            Permission.CanResolveSyncConflicts, "can_resolve_sync_conflicts", "test",
            HardlockLevel.None,
            new System.Collections.Generic.HashSet<SystemRole> { SystemRole.CameraOperator },
            IsAntiFraud: true, ExcludesCameraRole: true);

        Assert.Throws<InvalidOperationException>(() => invalid.Validate());
    }

    /// <summary>Bütün kataloq açılışda öz yoxlamasından keçir.</summary>
    [Fact]
    public void The_Whole_Catalog_Is_Self_Consistent()
    {
        foreach (var descriptor in PermissionCatalog.ByPermission.Values)
            descriptor.Validate();
    }
}
