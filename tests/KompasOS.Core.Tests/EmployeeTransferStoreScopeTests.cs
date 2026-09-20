using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: EmployeeTransferUseCase StoreScope integration.
// Submit: from+to scope check; Approve/Reject: both from+to loaded; Withdraw: from scope check.
#pragma warning disable CS0618

public class EmployeeTransferStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d870");
    private static readonly Guid StoreA = new("11111111-0000-0000-0000-00000000d870");
    private static readonly Guid StoreB = new("22222222-0000-0000-0000-00000000d870");
    private static readonly Guid StoreC = new("33333333-0000-0000-0000-00000000d870");
    private static readonly Guid Emp = new("cccccccc-0000-0000-0000-00000000d870");
    /// <summary>Sorğunu yaradan menecer — işçidən FƏRQLİ şəxs (menecer yolu).</summary>
    private static readonly Guid Manager = new("dddddddd-0000-0000-0000-00000000d870");

    [Fact]
    public async Task AllStores_Submit_from_A_to_B_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var r = await uc.SubmitAsync(scope, Tenant, Manager, Emp, StoreA, StoreB, "səbəb burada verilir");

        Assert.Equal(TransferOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_toStore_scope_xaricindədirsə_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { StoreA });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.SubmitAsync(scope, Tenant, Manager, Emp, StoreA, StoreB, "səbəb burada verilir"));

        Assert.Equal("transfer.submit", ex.Operation);
        Assert.Equal(StoreB, ex.AttemptedStoreId);
    }

    [Fact]
    public async Task ForStores_fromStore_scope_xaricindədirsə_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { StoreB });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.SubmitAsync(scope, Tenant, Manager, Emp, StoreA, StoreB, "səbəb burada verilir"));

        Assert.Equal(StoreA, ex.AttemptedStoreId);
    }

    [Fact]
    public async Task SingleStore_Approve_başqa_mağazadan_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.SubmitAsync(hrScope, Tenant, Manager, Emp, StoreA, StoreB, "səbəb burada verilir");
        var reqId = created.Request!.Id;

        var cameraScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), StoreC);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(cameraScope, Tenant, reqId, Guid.NewGuid()));

        Assert.Equal("transfer.approve", ex.Operation);
    }

    /// <summary>
    /// MENECER yolunda sorğu menecerin adına yazılır — işçinin yox.
    /// <para>
    /// Əvvəl <c>requestedBy</c> HƏMİŞƏ <c>employeeId</c> idi: sənəd «işçi özü istəyib»
    /// deyirdi və <c>WithdrawAsync</c> sorğunu yaratmamış işçini sahib sayırdı.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Menecer_yolunda_sorğu_MENECERIN_adına_yazılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var r = await uc.SubmitAsync(scope, Tenant, Manager, Emp, StoreA, StoreB, "səbəb burada verilir");

        Assert.Equal(Manager, r.Request!.RequestedBy);
        Assert.Equal(Emp, r.Request!.EmployeeId);
    }

    /// <summary>
    /// Sorğunu YARATMAYAN işçi onu geri çəkə bilmir; yaradan menecer isə bilir.
    /// Əvvəl tam TƏRSİ işləyirdi.
    /// </summary>
    [Fact]
    public async Task Menecerin_açdığı_sorğunu_işçi_geri_çəkə_bilmir()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.SubmitAsync(scope, Tenant, Manager, Emp, StoreA, StoreB, "səbəb burada verilir");
        var reqId = created.Request!.Id;

        var byEmployee = await uc.WithdrawAsync(scope, Tenant, reqId, Emp);
        Assert.Equal(TransferOutcome.Unauthorized, byEmployee.Outcome);

        var byManager = await uc.WithdrawAsync(scope, Tenant, reqId, Manager);
        Assert.Equal(TransferOutcome.Ok, byManager.Outcome);
    }

    private static EmployeeTransferUseCase MakeUc()
    {
        var employees = new TransferStubEmployees();
        employees.Add(Tenant, Emp, StoreA);
        return new EmployeeTransferUseCase(
            new InMemoryRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(),
            AlwaysAllowPermissions.Instance, employees);
    }

    private sealed class InMemoryRepo : IEmployeeTransferRepository
    {
        private readonly Dictionary<(Guid, Guid), EmployeeTransferRequest> _s = new();
        public Task<EmployeeTransferRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_s.TryGetValue((t, id), out var v) ? v : null);
        public Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid t, Guid empId, CancellationToken ct = default) =>
            Task.FromResult<EmployeeTransferRequest?>(null);
        public Task SaveAsync(EmployeeTransferRequest r, CancellationToken ct = default)
        { _s[(r.TenantId, r.Id)] = r; return Task.CompletedTask; }
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
