using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.SalesPoints;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: SalesPointsUseCase StoreScope integration.
// storeId aktorun scope-unda olmalıdır (Award + OpenDispute + Correct + Reverse + RejectDispute).
#pragma warning disable CS0618

public class SalesPointsStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d8d0");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d8d0");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d8d0");
    private static readonly Guid Emp = new("cccccccc-0000-0000-0000-00000000d8d0");

    [Fact]
    public async Task ForStores_öz_mağaza_Award_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var r = await uc.AwardAsync(scope, Tenant, Emp, ManagerStore, 10);

        Assert.Equal(PointsOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_Award_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AwardAsync(scope, Tenant, Emp, OtherStore, 10));

        Assert.Equal("points.award", ex.Operation);
        Assert.Equal(OtherStore, ex.AttemptedStoreId);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_Correct_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var award = await uc.AwardAsync(hrScope, Tenant, Emp, OtherStore, 10);
        var entryId = award.Entry!.Id;

        var camScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.CorrectAsync(camScope, Tenant, entryId, 5, Guid.NewGuid(), "düzəliş səbəbi burada"));

        Assert.Equal("points.correct", ex.Operation);
    }

    [Fact]
    public async Task AllStores_Reverse_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var award = await uc.AwardAsync(scope, Tenant, Emp, ManagerStore, 10);

        var r = await uc.ReverseAsync(scope, Tenant, award.Entry!.Id, Guid.NewGuid(), "geri qaytarılma səbəbi burada");

        Assert.NotEqual(PointsOutcome.NotFound, r.Outcome);
    }

    private static SalesPointsUseCase MakeUc() =>
        new(new InMemoryRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(), new TunableSystemLimits());

    private sealed class InMemoryRepo : IPointsEntryRepository
    {
        private readonly Dictionary<(Guid, Guid), PointsEntry> _s = new();
        public Task<PointsEntry?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_s.TryGetValue((t, id), out var v) ? v : null);
        public Task SaveAsync(PointsEntry e, CancellationToken ct = default)
        { _s[(e.TenantId, e.Id)] = e; return Task.CompletedTask; }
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
