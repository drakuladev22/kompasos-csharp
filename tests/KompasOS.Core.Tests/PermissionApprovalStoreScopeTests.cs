using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 11 D4: Store Manager öz mağazasının icazə sorğusunu təsdiq/rədd edə bilər,
// başqa mağazanınkinə toxuna bilməz. HR_Admin (AllStores) hər mağazada; Camera Operator
// (SingleStore) yalnız kioskun mağazası. Rədd səbəbi <10 hərfli olsa false qaytarılır
// (scope-dan ayrı biznes qaydası).
#pragma warning disable CS0618

public class PermissionApprovalStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d402");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d402");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d402");
    private static readonly Guid RequestId = new("cccccccc-0000-0000-0000-00000000d402");
    private static readonly Guid Approver = new("dddddddd-0000-0000-0000-00000000d402");

    [Fact]
    public async Task HrAdmin_AllStores_təsdiq_hər_mağazada_keçir()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionApprovalUseCase(store, new NoopAudit());
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        Assert.True(await uc.ApproveAsync(scope, ManagerStore, RequestId, Approver));
        Assert.True(await uc.ApproveAsync(scope, OtherStore, RequestId, Approver));

        Assert.Equal(2, store.SetStatusCalls);
    }

    [Fact]
    public async Task StoreManager_öz_mağazasında_təsdiq_uğurla()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionApprovalUseCase(store, new NoopAudit());
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ok = await uc.ApproveAsync(scope, ManagerStore, RequestId, Approver);

        Assert.True(ok);
        Assert.Equal(1, store.SetStatusCalls);
    }

    [Fact]
    public async Task StoreManager_başqa_mağazanın_təsdiqi_atılır()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionApprovalUseCase(store, new NoopAudit());
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(scope, OtherStore, RequestId, Approver));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("leave.step2.approve", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        Assert.Equal(0, store.SetStatusCalls);
    }

    [Fact]
    public async Task RejectAsync_də_scope_yoxlanılır()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionApprovalUseCase(store, new NoopAudit());
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        const string reason = "səbəb: yetkiniz yoxdur bu tarixdə";

        // Öz mağaza — keçir
        Assert.True(await uc.RejectAsync(scope, ManagerStore, RequestId, Approver, reason));

        // Başqa mağaza — throw
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RejectAsync(scope, OtherStore, RequestId, Approver, reason));

        Assert.Equal("leave.step2.reject", ex.Operation);
        Assert.Equal(1, store.SetStatusCalls);
    }

    [Fact]
    public async Task Legacy_imzalar_hələ_də_işləyir_backwards_compat()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionApprovalUseCase(store, new NoopAudit());

        Assert.True(await uc.ApproveAsync(RequestId, Approver));
        Assert.True(await uc.RejectAsync(RequestId, Approver, "kifayət qədər uzun səbəb"));

        Assert.Equal(2, store.SetStatusCalls);
    }

    private sealed class FakeFlowStore : IPermissionFlowStore
    {
        public int SetStatusCalls { get; private set; }
        public Task<Guid> CreateAsync(LeaveRequest request, CancellationToken ct = default)
            => Task.FromResult(request.Id);
        public Task<bool> SetStatusAsync(Guid requestId, LeaveStatus status, Guid actorId, CancellationToken ct = default)
        {
            SetStatusCalls++;
            return Task.FromResult(true);
        }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
