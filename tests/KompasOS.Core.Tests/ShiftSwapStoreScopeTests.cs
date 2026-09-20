using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

// Batch D — Wave 13 D9: ShiftSwapUseCase StoreScope integration.
// StoreId (varsa) scope-da olmalıdır — swap eyni-mağaza işçiləri arası nəzərdə tutulur.
namespace KompasOS.Core.Tests;

#pragma warning disable CS0618

public class ShiftSwapStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d890");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d890");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d890");
    private static readonly Guid Emp = new("cccccccc-0000-0000-0000-00000000d890");

    [Fact]
    public async Task ForStores_öz_mağaza_Submit_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var r = await uc.SubmitAsync(scope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: ManagerStore);

        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_Submit_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.SubmitAsync(scope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: OtherStore));

        Assert.Equal("swap.submit", ex.Operation);
    }

    [Fact]
    public async Task ForStores_storeId_null_scope_atlanır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var r = await uc.SubmitAsync(scope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: null);

        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_Approve_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.SubmitAsync(hrScope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: OtherStore);
        var reqId = created.Request!.Id;

        var camScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(camScope, Tenant, reqId, Guid.NewGuid()));

        Assert.Equal("swap.approve", ex.Operation);
    }

    /// <summary>
    /// RƏDD də mağaza sərhədinə tabedir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> yalnız <c>ApproveAsync</c> scope yoxlayırdı. Yəni A mağazasına
    /// çıxışı olmayan təsdiqçi həmin mağazanın sorğusunu təsdiqləyə bilmirdi, amma RƏDD
    /// EDƏ bilirdi. Rədd bağlayıcı qərardır: işçi həmin gün işə çıxmağa məcbur qalır,
    /// ona kritik bildiriş gedir, audit sətri rədd edənin adına yazılır.
    /// </para>
    /// </summary>
    [Fact]
    public async Task SingleStore_başqa_mağaza_Reject_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.SubmitAsync(
            hrScope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: OtherStore);

        var camScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RejectAsync(camScope, Tenant, created.Request!.Id, Guid.NewGuid(), "uyğun görülmədi"));

        Assert.Equal("swap.reject", ex.Operation);
    }

    /// <summary>Menecer qeydi də sorğunun mağazası ilə məhdudlaşır.</summary>
    [Fact]
    public async Task SingleStore_başqa_mağaza_MenecerQeydi_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.SubmitAsync(
            hrScope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: OtherStore);

        var camScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AttachManagerNoteAsync(camScope, Tenant, created.Request!.Id, Guid.NewGuid(), "qeyd"));

        Assert.Equal("swap.manager_note", ex.Operation);
    }

    /// <summary>Öz mağazasında rədd normal işləyir — qapı çox geniş bağlanmayıb.</summary>
    [Fact]
    public async Task Öz_mağazasında_Reject_işləyir()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });
        var created = await uc.SubmitAsync(
            scope, Tenant, Emp, new DateOnly(2026, 4, 1), "səbəb burada verilir", storeId: ManagerStore);

        var r = await uc.RejectAsync(
            scope, Tenant, created.Request!.Id, Guid.NewGuid(), "bu dəfə uyğun görülmədi");

        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
    }

    private static ShiftSwapUseCase MakeUc() =>
        new(new InMemoryRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(), new AllowAllPermissions());

    /// <summary>Bu sinif mağaza sərhədini yoxlayır — səlahiyyət qapısı qəsdən açıqdır ki,
    /// scope pozuntusunun icazə yoxlamasından ƏVVƏL atıldığı görünsün.</summary>
    private sealed class AllowAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryRepo : IShiftSwapRepository
    {
        private readonly Dictionary<(Guid, Guid), ShiftSwapRequest> _s = new();
        public Task<ShiftSwapRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_s.TryGetValue((t, id), out var v) ? v : null);
        public Task SaveAsync(ShiftSwapRequest r, CancellationToken ct = default)
        { _s[(r.TenantId, r.Id)] = r; return Task.CompletedTask; }

        // İnterfeysin sonradan genişləndirilmiş üzvləri — real in-memory davranışla
        // (boş `throw` yox, ki fake gələcək testlərdə də işlək qalsın).
        public Task<IReadOnlyList<ShiftSwapRequest>> ListPendingAsync(
            Guid tenantId, Guid? storeId = null, CancellationToken ct = default)
        {
            IReadOnlyList<ShiftSwapRequest> rows = _s.Values
                .Where(r => r.TenantId == tenantId && r.Status == SwapStatus.PendingApproval)
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<ShiftSwapRequest>> ListForEmployeeAsync(
            Guid tenantId, Guid employeeId, int limit, CancellationToken ct = default)
        {
            IReadOnlyList<ShiftSwapRequest> rows = _s.Values
                .Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId)
                .Take(limit)
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<ShiftSwapRequest?> FindOpenForDateAsync(
            Guid tenantId, Guid employeeId, DateOnly targetDate, CancellationToken ct = default)
            => Task.FromResult(_s.Values.FirstOrDefault(r =>
                r.TenantId == tenantId &&
                r.EmployeeId == employeeId &&
                r.TargetDate == targetDate &&
                r.Status == SwapStatus.PendingApproval));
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
