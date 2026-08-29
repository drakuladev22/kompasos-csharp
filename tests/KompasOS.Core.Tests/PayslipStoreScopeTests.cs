using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 12 D6: PayslipUseCase StoreScope integration.
// HR öz scope-undan kənar işçinin payslip-ini generasiya edə bilməz — kadr məlumatı
// mağaza sərhədini keçməməlidir.
#pragma warning disable CS0618

public class PayslipStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d603");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d603");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d603");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-00000000d603");

    [Fact]
    public async Task AllStores_HR_hər_mağaza_işçisinin_payslipini_yaradır()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var pdf = await uc.RenderMonthlyAsync(scope, ManagerStore, Emp, 2026, 3);

        Assert.NotEmpty(pdf);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_işçisinin_payslipini_yaradır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var pdf = await uc.RenderMonthlyAsync(scope, ManagerStore, Emp, 2026, 3);

        Assert.NotEmpty(pdf);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_işçisi_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RenderMonthlyAsync(scope, OtherStore, Emp, 2026, 3));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("payslip.render", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_işçisi_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RenderMonthlyAsync(scope, OtherStore, Emp, 2026, 3));
    }

    private static PayslipUseCase MakeUc() =>
        new(new FakeData(), new FakeRenderer(), new NoopAudit());

    private sealed class FakeData : IPayslipDataStore
    {
        public Task<PayslipData> GetMonthlyAsync(Guid employeeId, int year, int month, CancellationToken ct = default) =>
            Task.FromResult(new PayslipData(
                EmployeeId: employeeId, EmployeeName: "Test", Position: "Satıcı",
                Year: year, Month: month,
                BaseSalary: 1000m, Bonus: 100m, Overtime: 0m, Deductions: 50m, Net: 1050m,
                LineItems: new List<PayslipLineItem>()));
    }

    private sealed class FakeRenderer : IPayslipRenderer
    {
        public Task<byte[]> RenderAsync(PayslipData data, CancellationToken ct = default) =>
            Task.FromResult(new byte[] { 0x25, 0x50, 0x44, 0x46 });
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
