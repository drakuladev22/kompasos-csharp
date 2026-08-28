using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC §2/§3/§4 — <see cref="Employee"/> aqreqatının kritik invariantları:
/// iki-tier auth, kiosk PIN vs admin login, PIN lockout, effektiv icazə (override &gt; defolt),
/// kamera-scope defolt-təhlükəsizliyi, ChangePosition sonrası override təmizlənməsi.
/// <para>
/// Bu testlər aqreqatı <c>PinAuthUseCase</c> və gələcək <c>AdminLoginUseCase</c>-in yeni
/// portlar üstündə yenidən yazılışından ƏVVƏL harness kimi çıxış edir.
/// </para>
/// </summary>
public class EmployeeAggregateTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherStore = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Actor = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── AUTH İNVARIANTI ─────────────────────────── //

    [Fact]
    public void Requires_At_Least_One_Auth_Method()
    {
        // DB `chk_employee_auth` ilə eyni: PIN olmadan və (username+password) olmadan
        // Employee mövcud ola bilməz.
        Assert.Throws<InvalidOperationException>(() => Make(
            SystemRole.Seller, hasPin: false, username: null, hasPassword: false));
    }

    [Fact]
    public void PinOnly_Is_A_Valid_Auth_Combination_For_Store_Tier()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        Assert.True(emp.CanUseKioskPin);
    }

    [Fact]
    public void UsernamePassword_Alone_Is_Valid_For_Admin_Tier()
    {
        var emp = Make(SystemRole.HrAdmin, hasPin: false, username: "hr.admin", hasPassword: true);
        Assert.True(emp.RequiresAdminTierAuth);
        Assert.False(emp.CanUseKioskPin);
    }

    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.CameraOperator)]
    public void AdminTierRoles_Require_Admin_Login(SystemRole role)
    {
        var emp = Make(role, hasPin: false, username: "u", hasPassword: true);
        Assert.True(emp.RequiresAdminTierAuth);
    }

    [Theory]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.Seller)]
    public void StoreTierRoles_Do_Not_Require_Admin_Login(SystemRole role)
    {
        var emp = Make(role, hasPin: true, username: null, hasPassword: false);
        Assert.False(emp.RequiresAdminTierAuth);
    }

    [Fact]
    public void CameraOperator_Cannot_Use_Kiosk_Pin_Even_If_HasPin_Set()
    {
        // SPEC §2 istisnası — Kamera Nəzarətçisi kiosk PIN-i işlətmir.
        var emp = Make(SystemRole.CameraOperator, hasPin: true, username: "cam", hasPassword: true);
        Assert.False(emp.CanUseKioskPin);
    }

    [Fact]
    public void AssertAdminLoginAllowed_Blocks_Inactive_Or_Missing_Credentials()
    {
        var admin = Make(SystemRole.Admin, hasPin: false, username: "a", hasPassword: true);
        admin.Deactivate();
        Assert.Throws<InvalidOperationException>(() => admin.AssertAdminLoginAllowed());

        var noPwd = Make(SystemRole.Admin, hasPin: true, username: "b", hasPassword: false);
        Assert.Throws<InvalidOperationException>(() => noPwd.AssertAdminLoginAllowed());
    }

    // ─────────────────────────── PIN LOCKOUT (SPEC §2: 5 SƏHV → 15 DƏQ) ─────────────────────────── //

    [Fact]
    public void RegisterFailedPinAttempt_Requires_Utc()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        var localOffset = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.FromHours(4));
        Assert.Throws<ArgumentException>(() =>
            emp.RegisterFailedPinAttempt(localOffset, maxAttempts: 5, lockoutMinutes: 15));
    }

    [Fact]
    public void PinLockout_Triggers_On_Nth_Attempt()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        for (var i = 1; i <= 4; i++)
            Assert.False(emp.RegisterFailedPinAttempt(T0, maxAttempts: 5, lockoutMinutes: 15));

        // 5-ci səhv → kilid.
        Assert.True(emp.RegisterFailedPinAttempt(T0, maxAttempts: 5, lockoutMinutes: 15));
        Assert.True(emp.IsPinLocked(T0));
        Assert.True(emp.IsPinLocked(T0.AddMinutes(14)));
        Assert.False(emp.IsPinLocked(T0.AddMinutes(15)));   // pəncərə açılıq intervaldır: nowUtc < until
    }

    [Fact]
    public void SuccessfulPinAttempt_Clears_Counter_And_Lock()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        emp.RegisterFailedPinAttempt(T0, 5, 15);
        emp.RegisterFailedPinAttempt(T0, 5, 15);
        emp.RegisterSuccessfulPinAttempt();
        Assert.Equal(0, emp.PinSecurity.FailedAttempts);
        Assert.Null(emp.PinSecurity.LockedUntilUtc);
    }

    // ─────────────────────────── EFFEKTİV İCAZƏ (OVERRIDE > DEFOLT) ─────────────────────────── //

    [Fact]
    public void HasPermission_Falls_Back_To_Role_Defaults_When_No_Override()
    {
        var admin = Make(SystemRole.HrAdmin, hasPin: false, username: "h", hasPassword: true);
        Assert.True(admin.HasPermission(Permission.CanApproveLeaveAppeal, T0));
    }

    [Fact]
    public void Individual_Deny_Overrides_Role_Default_Grant()
    {
        var admin = Make(SystemRole.HrAdmin, hasPin: false, username: "h", hasPassword: true);
        admin.ApplyOverride(new PermissionOverride(
            Permission.CanApproveLeaveAppeal, PermissionEffect.Deny, Actor));
        Assert.False(admin.HasPermission(Permission.CanApproveLeaveAppeal, T0));
    }

    [Fact]
    public void Individual_Grant_Overrides_Role_Default_No_Grant()
    {
        var seller = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        Assert.False(seller.HasPermission(Permission.CanApproveLeaveAppeal, T0));

        seller.ApplyOverride(new PermissionOverride(
            Permission.CanApproveLeaveAppeal, PermissionEffect.Grant, Actor));
        Assert.True(seller.HasPermission(Permission.CanApproveLeaveAppeal, T0));
    }

    [Fact]
    public void Expired_Override_Is_Not_Applied()
    {
        var seller = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        seller.ApplyOverride(new PermissionOverride(
            Permission.CanApproveLeaveAppeal, PermissionEffect.Grant, Actor,
            ExpiresAt: T0));
        // T0 anında — ExpiresAt-a bərabər → aktiv deyil (nowUtc < ExpiresAt).
        Assert.False(seller.HasPermission(Permission.CanApproveLeaveAppeal, T0));
    }

    // ─────────────────────────── CHANGEPOSITION → OVERRIDE TƏMİZLƏNMƏSİ ─────────────────────────── //

    [Fact]
    public void ChangePosition_To_StoreTier_Strips_CameraOnly_Overrides()
    {
        // SPEC §3 SEC-001: kamera-only flag store-tier rolda qala bilməz.
        var cam = Make(SystemRole.CameraOperator, hasPin: false, username: "cam", hasPassword: true);
        cam.ApplyOverride(new PermissionOverride(
            Permission.CanIssueFines, PermissionEffect.Grant, Actor));

        var removed = cam.ChangePosition(Position.CreateSystemRole(SystemRole.StoreManager));
        Assert.Contains(Permission.CanIssueFines, removed);
        Assert.DoesNotContain(Permission.CanIssueFines, cam.Overrides.Keys);
    }

    [Fact]
    public void ChangePosition_Away_From_Root_Strips_RootOnly_Overrides()
    {
        var root = Make(SystemRole.Root, hasPin: false, username: "root", hasPassword: true);
        root.ApplyOverride(new PermissionOverride(
            Permission.CanManageBreakGlass, PermissionEffect.Grant, Actor));

        var removed = root.ChangePosition(Position.CreateSystemRole(SystemRole.Ceo));
        Assert.Contains(Permission.CanManageBreakGlass, removed);
    }

    // ─────────────────────────── KAMERA SCOPE (SPEC §4) ─────────────────────────── //

    [Fact]
    public void AssignStore_Only_For_CameraOperator()
    {
        var seller = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        Assert.Throws<InvalidOperationException>(() => seller.AssignStore(Store));
    }

    [Fact]
    public void CameraOperator_CanSeeStore_Only_After_Assignment()
    {
        // DEFOLT-TƏHLÜKƏSİZ: təyinat olmadan HEÇ NƏ görünmür (SPEC §4).
        var cam = Make(SystemRole.CameraOperator, hasPin: false, username: "cam", hasPassword: true);
        Assert.False(cam.CanSeeStore(Store));

        cam.AssignStore(Store);
        Assert.True(cam.CanSeeStore(Store));
        Assert.False(cam.CanSeeStore(OtherStore));

        cam.UnassignStore(Store);
        Assert.False(cam.CanSeeStore(Store));
    }

    [Fact]
    public void NonCameraRole_CanSeeStore_Uses_StoreId_Equality()
    {
        var seller = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false, storeId: Store);
        Assert.True(seller.CanSeeStore(Store));
        Assert.False(seller.CanSeeStore(OtherStore));
    }

    // ─────────────────────────── STRICT HIERARCHY ─────────────────────────── //

    [Fact]
    public void Outranks_Is_Strict_Not_Equal()
    {
        var hr1 = Make(SystemRole.HrAdmin, hasPin: false, username: "a", hasPassword: true);
        var hr2 = Make(SystemRole.HrAdmin, hasPin: false, username: "b", hasPassword: true);
        var seller = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);

        Assert.False(hr1.Outranks(hr2));    // bərabər pillə — false
        Assert.True(hr1.Outranks(seller));
        Assert.False(seller.Outranks(hr1));
    }

    // ─────────────────────────── ANONİMLƏŞDİRMƏ (SPEC §3.2) ─────────────────────────── //

    [Fact]
    public void Anonymize_Blocked_On_Active_Employee()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        Assert.Throws<InvalidOperationException>(() => emp.AnonymizePersonalData(T0));
    }

    [Fact]
    public void Anonymize_Clears_Pii_And_Is_Idempotent()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false,
            notificationEmail: "old@example.com", profilePhotoUrl: "https://x/y.jpg");
        emp.Deactivate();

        Assert.True(emp.AnonymizePersonalData(T0));
        Assert.Equal(EmployeeName.AnonymizedFirstName, emp.Name.FirstName);
        Assert.Equal(string.Empty, emp.Name.LastName);
        Assert.Null(emp.NotificationEmail);
        Assert.Null(emp.ProfilePhotoUrl);
        Assert.NotNull(emp.DataAnonymizedAt);

        // İdempotent: təkrar çağırış → false.
        Assert.False(emp.AnonymizePersonalData(T0.AddDays(1)));
    }

    [Fact]
    public void Activate_Is_Idempotent()
    {
        var emp = Make(SystemRole.Seller, hasPin: true, username: null, hasPassword: false);
        Assert.False(emp.Activate());       // artıq aktiv
        emp.Deactivate();
        Assert.True(emp.Activate());
        Assert.False(emp.Activate());       // yenidən idempotent
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static Employee Make(
        SystemRole role,
        bool hasPin,
        string? username,
        bool hasPassword,
        Guid? storeId = null,
        string? notificationEmail = null,
        string? profilePhotoUrl = null)
    {
        return new Employee(
            employeeId: Guid.NewGuid(),
            tenantId: Tenant,
            position: Position.CreateSystemRole(role),
            name: new EmployeeName("Test", "İşçi"),
            storeId: storeId,
            username: username,
            notificationEmail: notificationEmail,
            hasPassword: hasPassword,
            hasPin: hasPin,
            profilePhotoUrl: profilePhotoUrl);
    }
}
