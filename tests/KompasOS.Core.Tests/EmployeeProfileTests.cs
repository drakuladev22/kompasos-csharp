using System;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 2.8 — EmployeeProfileUseCase icazə süzgəci invariantları.</summary>
public class EmployeeProfileTests
{
    private static readonly Guid StoreA = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid StoreB = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    [Fact]
    public async Task Self_View_Is_Always_Allowed()
    {
        // Öz profilinə baxış HƏMİŞƏ açıqdır — flag tələb olunmur.
        var seller = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));
        Assert.True(await uc.CanViewAsync(seller, seller));
    }

    [Fact]
    public async Task Seller_Cannot_View_Other_Employee()
    {
        // Satıcının defolt flag-i yoxdur.
        var seller = MakeEmployee(SystemRole.Seller, store: StoreA);
        var other = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));
        Assert.False(await uc.CanViewAsync(seller, other));
    }

    [Fact]
    public async Task StoreManager_Cannot_View_Other_Store_Employee()
    {
        // Mağaza meneceri flag-ə sahib olsa da yalnız öz mağazasını görür.
        var mgr = MakeEmployee(SystemRole.StoreManager, store: StoreA);
        mgr.ApplyOverride(new PermissionOverride(Permission.CanViewEmployeeReports, PermissionEffect.Grant, GrantedBy: mgr.Id));
        var subj = MakeEmployee(SystemRole.Seller, store: StoreB);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));
        Assert.False(await uc.CanViewAsync(mgr, subj));
    }

    [Fact]
    public async Task HrAdmin_With_Flag_Can_View_Anyone()
    {
        var hr = MakeEmployee(SystemRole.HrAdmin);
        hr.ApplyOverride(new PermissionOverride(Permission.CanViewEmployeeReports, PermissionEffect.Grant, GrantedBy: hr.Id));
        var subj = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));
        Assert.True(await uc.CanViewAsync(hr, subj));
    }

    [Fact]
    public async Task Build_View_Throws_When_Not_Allowed()
    {
        var seller = MakeEmployee(SystemRole.Seller, store: StoreA);
        var other = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.BuildViewAsync(seller, other));
    }

    // ─────────── Hesab adı (login) — «İşçilər» panelində (2026-09-26) ───────────

    [Fact]
    public async Task Account_Managers_See_The_Login_Name()
    {
        // HR defolt olaraq həm profilə baxır, həm hesabları idarə edir.
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var seller = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));

        var view = await uc.BuildViewAsync(hr, seller);

        Assert.True(view.CanSeeAccount);
        Assert.Equal("u.seller", view.Username);
        Assert.Equal("u.seller", view.AccountText);
    }

    [Fact]
    public async Task Profile_Viewers_Without_Account_Rights_Do_Not_See_The_Login_Name()
    {
        // Mağaza meneceri öz filialının profilini GÖRÜR (can_view_employee_reports), lakin
        // hesabları idarə etmir — login girişin yarısıdır, ona çatmamalıdır.
        var mgr = MakeEmployee(SystemRole.StoreManager, store: StoreA);
        var seller = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));

        var view = await uc.BuildViewAsync(mgr, seller);

        Assert.False(view.CanSeeAccount);
        Assert.Null(view.Username);
        // «Hesab yoxdur» da YAZILMIR — o da məlumatdır.
        Assert.Null(view.AccountText);
    }

    [Fact]
    public async Task Everyone_Sees_Their_Own_Login_Name()
    {
        var seller = MakeEmployee(SystemRole.Seller, store: StoreA);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));

        var view = await uc.BuildViewAsync(seller, seller);

        Assert.Equal("u.seller", view.AccountText);
    }

    [Fact]
    public async Task A_Pin_Only_Employee_Is_Described_As_Having_No_Account()
    {
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var pinOnly = new Employee(
            employeeId: Guid.NewGuid(),
            tenantId: new Guid("11111111-1111-1111-1111-111111111111"),
            position: Position.CreateSystemRole(SystemRole.Seller),
            name: new EmployeeName("Yalnız", "PIN"),
            storeId: StoreA,
            username: null,
            hasPassword: false,
            hasPin: true);
        var uc = new EmployeeProfileUseCase(new FixedClock(T0));

        var view = await uc.BuildViewAsync(hr, pinOnly);

        Assert.StartsWith("Hesab yoxdur", view.AccountText, StringComparison.Ordinal);
    }
}
