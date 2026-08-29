using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 11 D4: Camera Operator (SingleStore) kioskun mağazasından kənar işçi üçün
// icazə sorğusu yarada bilməz; StoreScopeViolationException fail-closed atılır və repo
// çağırılmır. HR_Admin (AllStores) hər mağazada yarada bilər; Store Manager (ForStores)
// yalnız öz mağazasında.
#pragma warning disable CS0618

public class PermissionRequestStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d401");
    private static readonly Guid KioskStore = new("11111111-0000-0000-0000-00000000d401");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d401");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-00000000d401");

    [Fact]
    public async Task HrAdmin_AllStores_hər_mağazada_sorğu_yaradır()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionRequestUseCase(store, new NoopAudit());
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        _ = await uc.RequestAsync(scope, KioskStore, Emp, LeaveReason.Personal, null, null);
        _ = await uc.RequestAsync(scope, OtherStore, Emp, LeaveReason.Personal, null, null);

        Assert.Equal(2, store.CreateCalls);
    }

    [Fact]
    public async Task StoreManager_ForStores_öz_mağazasında_sorğu_yaradır()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionRequestUseCase(store, new NoopAudit());
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { KioskStore });

        var id = await uc.RequestAsync(scope, KioskStore, Emp, LeaveReason.Personal, null, null);

        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(1, store.CreateCalls);
    }

    [Fact]
    public async Task StoreManager_başqa_mağaza_işçisi_üçün_sorğu_qadağandır()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionRequestUseCase(store, new NoopAudit());
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { KioskStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RequestAsync(scope, OtherStore, Emp, LeaveReason.Personal, null, null));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("leave.step1.request", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        // Fail-closed: repo çağırılmadı
        Assert.Equal(0, store.CreateCalls);
    }

    [Fact]
    public async Task Camera_SingleStore_başqa_mağaza_atılır()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionRequestUseCase(store, new NoopAudit());
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RequestAsync(scope, OtherStore, Emp, LeaveReason.Personal, null, null));

        Assert.Equal(0, store.CreateCalls);
    }

    [Fact]
    public async Task Legacy_imza_hələ_də_işləyir_backwards_compat()
    {
        var store = new FakeFlowStore();
        var uc = new PermissionRequestUseCase(store, new NoopAudit());

        var id = await uc.RequestAsync(Emp, LeaveReason.Personal, null, null);

        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(1, store.CreateCalls);
    }

    private sealed class FakeFlowStore : IPermissionFlowStore
    {
        public int CreateCalls { get; private set; }
        public Task<Guid> CreateAsync(LeaveRequest request, CancellationToken ct = default)
        {
            CreateCalls++;
            return Task.FromResult(request.Id);
        }
        public Task<bool> SetStatusAsync(Guid requestId, LeaveStatus status, Guid actorId, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
