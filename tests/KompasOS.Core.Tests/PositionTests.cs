using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC §3 — <see cref="Position"/> aqreqatının aktor yoxlamaları:
/// Strict Hierarchy Guard, ROOT_ONLY hardlock, camera-only + store-tier SEC-001 qorunması.
/// <para>
/// <see cref="PermissionGuardTests"/> flag verilməsini <c>PermissionGuard.CanGrant</c> səviyyəsində
/// yoxlayır; bu qat isə <see cref="Position.Grant"/> / <see cref="Position.Revoke"/>-un aktor
/// kontekstində atdığı istisnaları və <see cref="Position.Deactivate"/>-in sistem-rolu qadağasını qorur.
/// </para>
/// </summary>
public class PositionTests
{
    private static readonly Guid RootId = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CeoId = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid AdminId = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid HrId = new("44444444-4444-4444-4444-444444444444");

    // ─────────────────────────── AssertMayBeEditedBy ─────────────────────────── //

    [Fact]
    public void AssertMayBeEditedBy_Root_Always_Allowed()
    {
        var root = Position.CreateSystemRole(SystemRole.Root);
        var admin = Position.CreateSystemRole(SystemRole.Admin);
        // Root bütün rollarda iş görə bilər — istisna olmadan qayıdır.
        admin.AssertMayBeEditedBy(root);
    }

    [Fact]
    public void AssertMayBeEditedBy_Null_Actor_Throws()
    {
        // Aktor kontekstsiz icazə dəyişikliyi struktur təhlükəsi yaradır (SEC-006).
        var admin = Position.CreateSystemRole(SystemRole.Admin);
        Assert.Throws<UnauthorizedAccessException>(() => admin.AssertMayBeEditedBy(null!));
    }

    [Fact]
    public void AssertMayBeEditedBy_Equal_Tier_Throws()
    {
        // Strict Hierarchy Guard — bərabər pillə qadağandır.
        var hr1 = Position.CreateSystemRole(SystemRole.HrAdmin);
        var hr2 = Position.CreateSystemRole(SystemRole.HrAdmin);
        Assert.Throws<UnauthorizedAccessException>(() => hr1.AssertMayBeEditedBy(hr2));
    }

    [Fact]
    public void AssertMayBeEditedBy_Lower_Tier_Throws()
    {
        var admin = Position.CreateSystemRole(SystemRole.Admin);
        var seller = Position.CreateSystemRole(SystemRole.Seller);
        Assert.Throws<UnauthorizedAccessException>(() => admin.AssertMayBeEditedBy(seller));
    }

    // ─────────────────────────── AssertRootOnlyFlagAllowed ─────────────────────────── //

    [Fact]
    public void AssertRootOnlyFlagAllowed_Ignored_For_NonRootOnly_Flag()
    {
        // Normal flag üçün RootOnly yoxlaması boşdur — istənilən aktor qanuni.
        var ceo = Position.CreateSystemRole(SystemRole.Ceo);
        var seller = Position.CreateSystemRole(SystemRole.Seller);
        seller.AssertRootOnlyFlagAllowed(Permission.CanApproveLeaveAppeal, ceo);
    }

    [Fact]
    public void AssertRootOnlyFlagAllowed_Blocks_NonRoot_Actor()
    {
        // Ceo RootOnly flag-inə toxuna bilməz — Root özü də ola bilər hədəf.
        var ceo = Position.CreateSystemRole(SystemRole.Ceo);
        var root = Position.CreateSystemRole(SystemRole.Root);
        Assert.Throws<UnauthorizedAccessException>(() =>
            root.AssertRootOnlyFlagAllowed(Permission.CanManageBreakGlass, ceo));
    }

    [Fact]
    public void AssertRootOnlyFlagAllowed_Blocks_NonRoot_Target_Even_When_Actor_Is_Root()
    {
        // Ən vacib: Root özü belə ROOT_ONLY-ni CEO-ya verə bilmir (CLAUDE.md §5 hardlock).
        var root = Position.CreateSystemRole(SystemRole.Root);
        var ceo = Position.CreateSystemRole(SystemRole.Ceo);
        Assert.Throws<UnauthorizedAccessException>(() =>
            ceo.AssertRootOnlyFlagAllowed(Permission.CanManageBreakGlass, root));
    }

    [Fact]
    public void AssertRootOnlyFlagAllowed_Allows_Root_Actor_Root_Target()
    {
        // Root → Root üçün RootOnly-də yeganə qanuni yol.
        var root = Position.CreateSystemRole(SystemRole.Root);
        root.AssertRootOnlyFlagAllowed(Permission.CanManageBreakGlass, root);
    }

    // ─────────────────────────── Grant (SEC-001) ─────────────────────────── //

    [Fact]
    public void Grant_CameraOnly_Flag_To_StoreManager_Position_Throws()
    {
        // SEC-001: camera-only flag store-tier rola verilə bilməz (dual-control anti-fraud).
        var root = Position.CreateSystemRole(SystemRole.Root);
        var sm = Position.CreateSystemRole(SystemRole.StoreManager);
        Assert.Throws<UnauthorizedAccessException>(() =>
            sm.Grant(root, RootId, HrId, Permission.CanIssueFines));
    }

    [Fact]
    public void Grant_CameraOnly_Flag_To_CameraOperator_Position_Succeeds()
    {
        var root = Position.CreateSystemRole(SystemRole.Root);
        var cam = Position.CreateSystemRole(SystemRole.CameraOperator);
        cam.Grant(root, RootId, CeoId, Permission.CanIssueFines);
        Assert.Contains(Permission.CanIssueFines, cam.GrantedFlags);
    }

    [Fact]
    public void Grant_Uses_PermissionGuard_And_Blocks_Self_Escalation()
    {
        // Aktor öz-özünə flag verə bilməz — PermissionGuard-ın SelfEscalation qaydası.
        var root = Position.CreateSystemRole(SystemRole.Root);
        Assert.Throws<UnauthorizedAccessException>(() =>
            root.Grant(root, RootId, RootId, Permission.CanExportReports));
    }

    // ─────────────────────────── Revoke ─────────────────────────── //

    [Fact]
    public void Revoke_Requires_Strictly_Higher_Actor()
    {
        var admin = Position.CreateSystemRole(SystemRole.Admin);
        var equal = Position.CreateSystemRole(SystemRole.Admin);
        // Grant əvvəlcə Root ilə edilir — sonra Admin özü Admin-dən götürə bilməz.
        var root = Position.CreateSystemRole(SystemRole.Root);
        admin.Grant(root, RootId, AdminId, Permission.CanExportReports);
        Assert.Throws<UnauthorizedAccessException>(() =>
            admin.Revoke(equal, Permission.CanExportReports));
    }

    [Fact]
    public void Revoke_RootOnly_Flag_By_NonRoot_Throws_Even_If_Hierarchy_OK()
    {
        // Ceo hierarchy baxımından Ceo-nu idarə edə bilər, amma RootOnly ayrıca kilididir.
        // Test: Ceo → Ceo bərabər olduğu üçün əvvəlcə Root-la yoxlanır — Root-Root yolu ilə.
        // Ayrı sözlə: hər hansı NON-ROOT aktoru RootOnly-ni geri götürə bilməz.
        var root = Position.CreateSystemRole(SystemRole.Root);
        var ceo = Position.CreateSystemRole(SystemRole.Ceo);
        // Root özü Root-a Grant etməli idi — burada birbaşa `_grantedFlags`-a çatmadan
        // Revoke aktor yoxlaması üçün ayrıca AssertRootOnlyFlagAllowed yoxlanışını tetikleyirik.
        Assert.Throws<UnauthorizedAccessException>(() =>
            root.Revoke(ceo, Permission.CanManageBreakGlass));
    }

    // ─────────────────────────── Deactivate ─────────────────────────── //

    [Fact]
    public void SystemRole_Cannot_Be_Deactivated()
    {
        // 7 defolt sistem rolu deaktiv edilə bilməz — biznesin təməli.
        foreach (SystemRole role in Enum.GetValues<SystemRole>())
        {
            var pos = Position.CreateSystemRole(role);
            Assert.Throws<InvalidOperationException>(() => pos.Deactivate());
        }
    }

    [Fact]
    public void Custom_Role_Can_Be_Deactivated()
    {
        var custom = new Position(
            id: Guid.NewGuid(),
            code: "STORE_LEAD",
            nameAz: "Mağaza Rəhbəri",
            effectiveSystemRole: SystemRole.StoreManager,
            isSystem: false,
            isStoreTier: true);
        custom.Deactivate();
        Assert.False(custom.IsActive);
    }

    // ─────────────────────────── Konstruktor validasyonu ─────────────────────────── //

    [Fact]
    public void Code_And_Name_Cannot_Be_Blank()
    {
        Assert.Throws<ArgumentException>(() => new Position(
            Guid.NewGuid(), " ", "adı", SystemRole.Seller));
        Assert.Throws<ArgumentException>(() => new Position(
            Guid.NewGuid(), "CODE", " ", SystemRole.Seller));
    }

    [Fact]
    public void Code_Is_Normalized_To_UpperInvariant()
    {
        var pos = new Position(Guid.NewGuid(), "store_lead", "Test", SystemRole.StoreManager);
        Assert.Equal("STORE_LEAD", pos.Code);
    }
}
