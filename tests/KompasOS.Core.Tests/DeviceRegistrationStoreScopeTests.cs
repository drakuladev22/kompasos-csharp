using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 12 D6: DeviceRegistrationUseCase.ApproveAsync StoreScope integration.
// Store Manager öz mağazasından kənar kioskun təsdiqinə keçə bilməz.
#pragma warning disable CS0618

public class DeviceRegistrationStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d600");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d600");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d600");
    private static readonly Guid Admin = new("bbbbbbbb-0000-0000-0000-00000000d600");
    private static readonly Guid Device = new("cccccccc-0000-0000-0000-00000000d600");

    [Fact]
    public async Task AllStores_HR_hər_mağaza_kioskunu_təsdiqləyir()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var ok = await uc.ApproveAsync(scope, Device, Admin, ManagerStore);

        Assert.True(ok);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_təsdiq_uğurla()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ok = await uc.ApproveAsync(scope, Device, Admin, ManagerStore);

        Assert.True(ok);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_təsdiq_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(scope, Device, Admin, OtherStore));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("device.approve", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_təsdiq_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(scope, Device, Admin, OtherStore));
    }

    private static DeviceRegistrationUseCase MakeUc() =>
        new(new FakeDevices(), new FakeRoot(), new NoopAudit(), AlwaysAllowPermissions.Instance);

    private sealed class FakeDevices : IDeviceStore
    {
        public Task<int> CountActiveAsync(CancellationToken ct = default) => Task.FromResult(0);
        public Task<Guid?> FindIdByFingerprintAsync(string fp, CancellationToken ct = default) => Task.FromResult<Guid?>(null);
        public Task<Guid> CreatePendingAsync(string uuid, string name, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeRoot : IRootControlService
    {
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>("100");
        public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
