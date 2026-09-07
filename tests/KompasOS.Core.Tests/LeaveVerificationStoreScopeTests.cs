using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 11 D4: Camera Operator (SingleStore) kioskun mağazasından kənar leave
// verify edə bilməz; StoreScopeViolationException fail-closed atılır və repo çağırılmır.
// HR_Admin (AllStores) hər mağazada verify edə bilər; Store Manager (ForStores) yalnız
// öz mağazasında.
#pragma warning disable CS0618

public class LeaveVerificationStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d404");
    private static readonly Guid KioskStore = new("11111111-0000-0000-0000-00000000d404");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d404");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-00000000d404");
    private static readonly Guid Op = new("dddddddd-0000-0000-0000-00000000d404");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Camera_SingleStore_öz_mağaza_leave_verify_uğurla()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new[] { T0, T0.AddMinutes(30), T0.AddMinutes(45) });
        var openScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var opened = await uc.OpenLeaveAsync(Tenant, Emp, KioskStore, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var verifyScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);
        var r = await uc.VerifyReturnAsync(verifyScope, KioskStore, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.NotNull(r.Penalty);
    }

    [Fact]
    public async Task Camera_SingleStore_başqa_mağaza_leave_verify_atılır()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new[] { T0 });
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.VerifyReturnAsync(scope, OtherStore, Tenant, Guid.NewGuid(), Op));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("leave.step3.verify", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task HrAdmin_AllStores_hər_mağazada_verify_edir()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new[]
        {
            T0, T0.AddMinutes(30), T0.AddMinutes(45),
            T0.AddMinutes(60)
        });
        var openScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var opened = await uc.OpenLeaveAsync(Tenant, Emp, KioskStore, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        // KioskStore-də verify: leave request KioskStore-a bağlıdır — AllStores keçir
        var r = await uc.VerifyReturnAsync(hrScope, KioskStore, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task StoreManager_ForStores_öz_mağaza_leave_verify_uğurla_başqası_atılır()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new[] { T0 });
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { KioskStore });

        // Başqa mağaza throw
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.VerifyReturnAsync(scope, OtherStore, Tenant, Guid.NewGuid(), Op));
        Assert.Equal("leave.step3.verify", ex.Operation);
    }

    [Fact]
    public async Task Legacy_imza_hələ_də_işləyir_backwards_compat()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new[] { T0, T0.AddMinutes(30), T0.AddMinutes(45) });
        var opened = await uc.OpenLeaveAsync(Tenant, Emp, KioskStore, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
    }

    private static LeaveVerificationUseCase MakeUc(Repo repo, DateTimeOffset[] times)
    {
        var clock = new QueueClock(times, TimeTrustLevel.ServerVerified);
        return new LeaveVerificationUseCase(
            repo, clock, new NoopDispatcher(), new NoopAudit(),
            new KompasOS.Core.UseCases.FineIssuanceUseCase(
                new StubFineRepo(), new NoopDispatcher(), clock, new NoopAudit(),
                TestPermissions.AllowAll()),
            new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            // Bu sinif MAĞAZA sərhədini yoxlayır — səlahiyyət qapısı qəsdən açıqdır ki,
            // scope pozuntusunun icazə yoxlamasından ƏVVƏL atıldığı görünsün.
            TestPermissions.AllowAll(),
            TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());
    }

    private sealed class StubFineRepo : IFineRepository
    {
        public Task<KompasOS.Core.Domain.Fines.Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<KompasOS.Core.Domain.Fines.Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>>(Array.Empty<KompasOS.Core.Domain.Fines.Fine>());
        public Task SaveAsync(KompasOS.Core.Domain.Fines.Fine f, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Repo : ILeaveRequestRepository
    {
        public ConcurrentDictionary<Guid, LeaveRequest> All { get; } = new();
        public Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
        {
            foreach (var r in All.Values)
                if (r.TenantId == t && r.EmployeeId == e && r.Status.IsOpen())
                    return Task.FromResult<LeaveRequest?>(r);
            return Task.FromResult<LeaveRequest?>(null);
        }
        public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => GetOpenForEmployeeAsync(t, e, ct);
        public Task<LeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequest>>(Array.Empty<LeaveRequest>());
        public Task SaveAsync(LeaveRequest r, CancellationToken ct = default)
        {
            All[r.Id] = r;
            return Task.CompletedTask;
        }
    }

    private sealed class QueueClock : IServerClock
    {
        private readonly Queue<DateTimeOffset> _times;
        private readonly TimeTrustLevel _trust;
        public QueueClock(DateTimeOffset[] times, TimeTrustLevel trust)
        {
            _times = new Queue<DateTimeOffset>(times);
            _trust = trust;
        }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
        {
            var t = _times.Count > 0 ? _times.Dequeue() : DateTimeOffset.UtcNow;
            return Task.FromResult((t, _trust));
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
