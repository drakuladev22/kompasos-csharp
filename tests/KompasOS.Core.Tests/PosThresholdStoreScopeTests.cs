using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 12 D5: PosThresholdUseCase StoreScope integration.
// Store Manager öz mağazasından kənar işçiyə POS həddi təyin edə bilməz.
#pragma warning disable CS0618

public class PosThresholdStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d501");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d501");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d501");
    private static readonly Guid Root = new("bbbbbbbb-0000-0000-0000-00000000d501");
    private static readonly Guid Seller = new("cccccccc-0000-0000-0000-00000000d501");

    [Fact]
    public async Task AllStores_HR_hər_mağazada_set_edir()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var saved = await uc.SetThresholdAsync(scope, ManagerStore, Tenant, Root, Seller, 10m, false, false, "izah");

        Assert.Equal(10m, saved.MaxDiscountPct);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_set_uğurla()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var saved = await uc.SetThresholdAsync(scope, ManagerStore, Tenant, Root, Seller, 10m, false, false, "izah");

        Assert.Equal(10m, saved.MaxDiscountPct);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_set_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.SetThresholdAsync(scope, OtherStore, Tenant, Root, Seller, 10m, false, false, "izah"));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("pos.threshold.set", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_revoke_atılır()
    {
        var uc = MakeUc();
        // Öncə HR ilə set edir
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        await uc.SetThresholdAsync(hrScope, ManagerStore, Tenant, Root, Seller, 10m, false, false, "izah");

        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RevokeThresholdAsync(scope, OtherStore, Tenant, Root, Seller));

        Assert.Equal("pos.threshold.revoke", ex.Operation);
    }

    private static PosThresholdUseCase MakeUc()
    {
        var roles = new Dictionary<Guid, SystemRole>
        {
            [Root] = SystemRole.Root,
            [Seller] = SystemRole.Seller,
        };
        return new PosThresholdUseCase(
            new InMemoryRepo(),
            FakePerms.WithFlag(Permission.CanManagePosThresholds),
            new FakeRoleLookup(roles),
            new FakeClock(),
            new NoopAudit());
    }

    private sealed class InMemoryRepo : IPosThresholdRepository
    {
        private readonly ConcurrentDictionary<(Guid, Guid), PosPermissionThreshold> _store = new();
        public Task<PosPermissionThreshold?> GetForEmployeeAsync(Guid tenantId, Guid empId, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue((tenantId, empId), out var v) ? v : null);
        public Task SaveAsync(PosPermissionThreshold t, CancellationToken ct = default)
        { _store[(t.TenantId, t.EmployeeId)] = t; return Task.CompletedTask; }
    }

    private sealed class FakeRoleLookup : IPosThresholdRoleLookup
    {
        private readonly Dictionary<Guid, SystemRole> _roles;
        public FakeRoleLookup(Dictionary<Guid, SystemRole> roles) => _roles = roles;
        public Task<SystemRole?> GetRoleAsync(Guid empId, CancellationToken ct = default) =>
            Task.FromResult<SystemRole?>(_roles.TryGetValue(empId, out var r) ? r : null);
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _granted;
        private FakePerms(HashSet<Permission> g) => _granted = g;
        public static FakePerms WithFlag(Permission p) => new(new HashSet<Permission> { p });
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains(PermissionCatalog.FromDbKey(key)));
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
