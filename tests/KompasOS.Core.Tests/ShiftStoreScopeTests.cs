using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 10 D3: Store Manager başqa mağazanın növbəsini başladıb/bitirə bilməz;
// HR_Admin (AllStores) hər hansı mağazada işləyir; Camera Operator (SingleStore) yalnız
// öz kioskunun bağlı olduğu mağaza. Fail-closed: StoreScopeViolationException atılır və
// repo çağırılmır.
#pragma warning disable CS0618

public class ShiftStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-000000000d31");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-000000000d31");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000d32");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-000000000d31");
    private static readonly Guid ShiftId = new("cccccccc-0000-0000-0000-000000000d31");

    [Fact]
    public async Task HrAdmin_AllStores_hər_hansı_mağazada_növbə_başladır()
    {
        var shifts = new FakeShiftStore();
        var uc = new ShiftUseCase(new FakeClock(), shifts, new NoopAudit());
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        _ = await uc.StartAsync(scope, Emp, ManagerStore);
        _ = await uc.StartAsync(scope, Emp, OtherStore);

        Assert.Equal(2, shifts.StartCalls);
    }

    [Fact]
    public async Task StoreManager_öz_mağazasında_növbə_başladır_uğurla()
    {
        var shifts = new FakeShiftStore();
        var uc = new ShiftUseCase(new FakeClock(), shifts, new NoopAudit());
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var id = await uc.StartAsync(scope, Emp, ManagerStore);

        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(1, shifts.StartCalls);
    }

    [Fact]
    public async Task StoreManager_başqa_mağazanın_növbəsini_başlada_bilməz()
    {
        var shifts = new FakeShiftStore();
        var uc = new ShiftUseCase(new FakeClock(), shifts, new NoopAudit());
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.StartAsync(scope, Emp, OtherStore));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("shift.start", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        // Fail-closed: repo əl vurulmadı
        Assert.Equal(0, shifts.StartCalls);
    }

    [Fact]
    public async Task EndAsync_də_scope_yoxlanılır()
    {
        var shifts = new FakeShiftStore();
        var uc = new ShiftUseCase(new FakeClock(), shifts, new NoopAudit());
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        // Öz mağazasında keçir
        Assert.True(await uc.EndAsync(scope, ShiftId, ManagerStore, Emp, handoffNote: null));
        // Başqa mağazada throw
        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.EndAsync(scope, ShiftId, OtherStore, Emp, handoffNote: null));

        Assert.Equal(1, shifts.EndCalls);
    }

    [Fact]
    public async Task Legacy_imza_hələ_də_işləyir_backwards_compat()
    {
        var shifts = new FakeShiftStore();
        var uc = new ShiftUseCase(new FakeClock(), shifts, new NoopAudit());

        var id = await uc.StartAsync(Emp, ManagerStore);
        var ok = await uc.EndAsync(id, Emp, "handoff");

        Assert.True(ok);
        Assert.Equal(1, shifts.StartCalls);
        Assert.Equal(1, shifts.EndCalls);
    }

    private sealed class FakeShiftStore : IShiftStore
    {
        public int StartCalls { get; private set; }
        public int EndCalls { get; private set; }

        public Task<Guid> StartAsync(Guid employeeId, Guid storeId, DateTimeOffset serverTime, CancellationToken ct = default)
        {
            StartCalls++;
            return Task.FromResult(Guid.NewGuid());
        }

        public Task<bool> EndAsync(Guid shiftId, DateTimeOffset serverTime, string? handoffNote, CancellationToken ct = default)
        {
            EndCalls++;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((DateTimeOffset.UtcNow, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
