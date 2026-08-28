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
}
