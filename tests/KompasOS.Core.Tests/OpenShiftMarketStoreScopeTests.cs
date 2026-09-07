using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.OpenShifts;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.OpenShifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: OpenShiftMarketUseCase StoreScope integration.
// Slot.StoreId aktorun scope-unda olmalıdır — post/claim/release/cancel.
#pragma warning disable CS0618

public class OpenShiftMarketStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d880");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d880");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d880");
    private static readonly Guid WorkMode = new("ffffffff-0000-0000-0000-00000000d880");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d880");

    [Fact]
    public async Task ForStores_öz_mağaza_post_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });
        var slot = new OpenShiftSlot(ManagerStore, new DateOnly(2026, 4, 1), WorkMode);

        var r = await uc.PostAsync(scope, Tenant, slot, Actor);

        Assert.Equal(OpenShiftOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_post_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });
        var slot = new OpenShiftSlot(OtherStore, new DateOnly(2026, 4, 1), WorkMode);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.PostAsync(scope, Tenant, slot, Actor));

        Assert.Equal("openshift.post", ex.Operation);
        Assert.Equal(OtherStore, ex.AttemptedStoreId);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_claim_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var slot = new OpenShiftSlot(OtherStore, new DateOnly(2026, 4, 1), WorkMode);
        var created = await uc.PostAsync(hrScope, Tenant, slot, Actor);
        var postingId = created.Posting!.Id;

        var cameraScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ClaimAsync(cameraScope, Tenant, postingId, Guid.NewGuid()));

        Assert.Equal("openshift.claim", ex.Operation);
    }

    [Fact]
    public async Task AllStores_release_hər_mağaza_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var slot = new OpenShiftSlot(ManagerStore, new DateOnly(2026, 4, 1), WorkMode);
        var created = await uc.PostAsync(scope, Tenant, slot, Actor);

        // Release: hələ Open (Claimed deyil), ona görə InvalidState — amma scope check keçir.
        var r = await uc.ReleaseAsync(scope, Tenant, created.Posting!.Id, Actor, "buraxılış səbəbi burada");

        Assert.NotEqual(OpenShiftOutcome.NotFound, r.Outcome);
    }

    private static OpenShiftMarketUseCase MakeUc() =>
        new(new InMemoryRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(),
            TestPermissions.AllowAll());

    private sealed class InMemoryRepo : IOpenShiftRepository
    {
        private readonly Dictionary<(Guid, Guid), OpenShiftPosting> _s = new();
        public Task<OpenShiftPosting?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_s.TryGetValue((t, id), out var v) ? v : null);
        public Task<OpenShiftPosting?> FindOpenBySlotAsync(Guid t, OpenShiftSlot slot, CancellationToken ct = default) =>
            Task.FromResult<OpenShiftPosting?>(null);
        public Task<IReadOnlyList<OpenShiftPosting>> ListOpenAsync(Guid t, IReadOnlyCollection<Guid> stores, DateOnly from, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpenShiftPosting>>(Array.Empty<OpenShiftPosting>());
        public Task<bool> TryClaimAsync(Guid t, Guid pid, Guid empId, DateTimeOffset when, CancellationToken ct = default) =>
            Task.FromResult(true);
        public Task SaveAsync(OpenShiftPosting p, CancellationToken ct = default)
        { _s[(p.TenantId, p.Id)] = p; return Task.CompletedTask; }
        public Task<IReadOnlyList<OpenShiftPosting>> ListExpiredOpenAsync(Guid t, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpenShiftPosting>>(Array.Empty<OpenShiftPosting>());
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
