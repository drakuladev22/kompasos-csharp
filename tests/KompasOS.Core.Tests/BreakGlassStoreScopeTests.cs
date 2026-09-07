using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.BreakGlass;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.BreakGlass;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: BreakGlassUseCase XÜSUSİ StoreScope tələbi.
// Root-only fövqəladə giriş — AllStores mütləq.
#pragma warning disable CS0618

public class BreakGlassStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d8c0");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d8c0");
    private static readonly Guid Trustee = new("bbbbbbbb-0000-0000-0000-00000000d8c0");

    [Fact]
    public async Task ForStores_RequestGrant_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RequestGrantAsync(scope, Tenant, Trustee, "təcili problem baş verdi bu səbəbdən", 15, 3));

        Assert.Equal("bg.request", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_ApproveGrant_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveGrantAsync(scope, Tenant, Guid.NewGuid(), Trustee, 60));

        Assert.Equal("bg.approve", ex.Operation);
    }

    [Fact]
    public async Task ForStores_RejectGrant_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RejectGrantAsync(scope, Tenant, Guid.NewGuid(), Trustee, "səbəb burada verilir"));

        Assert.Equal("bg.reject", ex.Operation);
    }

    [Fact]
    public async Task ForStores_RevokeGrant_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RevokeGrantAsync(scope, Tenant, Guid.NewGuid(), Trustee, "geri alındı"));

        Assert.Equal("bg.revoke", ex.Operation);
    }

    private static BreakGlassUseCase MakeUc() =>
        new(new StubRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(), AlwaysAllowPermissions.Instance);

    private sealed class StubRepo : IBreakGlassRepository
    {
        public Task<BreakGlassTrustee?> FindActiveTrusteeAsync(Guid t, Guid emp, CancellationToken ct = default) =>
            Task.FromResult<BreakGlassTrustee?>(null);
        public Task<int> CountApprovedGrantsInMonthAsync(Guid t, Guid emp, int y, int m, CancellationToken ct = default) =>
            Task.FromResult(0);
        public Task<BreakGlassGrant?> GetGrantAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<BreakGlassGrant?>(null);
        public Task<BreakGlassGrant?> FindActiveGrantAsync(Guid t, Guid emp, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<BreakGlassGrant?>(null);
        public Task SaveGrantAsync(BreakGlassGrant g, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveTrusteeAsync(BreakGlassTrustee t, CancellationToken ct = default) => Task.CompletedTask;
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
