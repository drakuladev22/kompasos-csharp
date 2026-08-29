using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 10 D3: Camera Operator (SingleStore) kioskun mağazasından kənar qayıdışı
// təsdiq edə bilməz; StoreScopeViolationException fail-closed atılır və repo çağırılmır.
// HR_Admin (AllStores) hər mağazada təsdiq edə bilər.
#pragma warning disable CS0618

public class ReturnConfirmationStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-000000000d38");
    private static readonly Guid KioskStore = new("11111111-0000-0000-0000-000000000d38");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000d38");
    private static readonly Guid Confirmer = new("bbbbbbbb-0000-0000-0000-000000000d38");
    private static readonly Guid RequestId = new("cccccccc-0000-0000-0000-000000000d38");

    [Fact]
    public async Task Camera_SingleStore_öz_mağaza_qayıdışını_təsdiq_edir()
    {
        var store = new FakeFlowStore();
        var uc = new ReturnConfirmationUseCase(store, new NoopAudit());
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);

        var ok = await uc.ConfirmAsync(scope, KioskStore, RequestId, Confirmer);

        Assert.True(ok);
        Assert.Equal(1, store.SetStatusCalls);
    }

    [Fact]
    public async Task Camera_SingleStore_başqa_mağaza_qayıdışı_atılır()
    {
        var store = new FakeFlowStore();
        var uc = new ReturnConfirmationUseCase(store, new NoopAudit());
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ConfirmAsync(scope, OtherStore, RequestId, Confirmer));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("return.confirm", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        // Fail-closed: repo əl vurulmadı
        Assert.Equal(0, store.SetStatusCalls);
    }

    [Fact]
    public async Task HrAdmin_AllStores_hər_mağazada_təsdiq_edir()
    {
        var store = new FakeFlowStore();
        var uc = new ReturnConfirmationUseCase(store, new NoopAudit());
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        Assert.True(await uc.ConfirmAsync(scope, KioskStore, RequestId, Confirmer));
        Assert.True(await uc.ConfirmAsync(scope, OtherStore, RequestId, Confirmer));

        Assert.Equal(2, store.SetStatusCalls);
    }

    [Fact]
    public async Task Legacy_imza_hələ_də_işləyir_backwards_compat()
    {
        var store = new FakeFlowStore();
        var uc = new ReturnConfirmationUseCase(store, new NoopAudit());

        var ok = await uc.ConfirmAsync(RequestId, Confirmer);

        Assert.True(ok);
        Assert.Equal(1, store.SetStatusCalls);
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
