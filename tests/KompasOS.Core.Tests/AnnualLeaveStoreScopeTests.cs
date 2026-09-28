using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 11 D4: Store Manager öz mağazasının işçisinin illik məzuniyyətini idarə
// edə bilər (SPEC TENANT_ISOLATION_ANALYSIS D4); başqa mağazanın işçisinə toxuna bilməz.
// AnnualLeaveRequest aqreqatı StoreId daşımır — employeeStoreId method arg-la ötürülür
// və defense-in-depth qatı yaradır. Fail-closed: nə balans azaldılır, nə aqreqat mutasiya
// edilir StoreScopeViolationException atıldıqda.
#pragma warning disable CS0618

public class AnnualLeaveStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d403");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d403");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d403");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-00000000d403");
    private static readonly Guid Hr = new("dddddddd-0000-0000-0000-00000000d403");
    private static readonly DateOnly Start = new(2026, 6, 1);
    private static readonly DateOnly End = new(2026, 6, 10);
    private static readonly DateTimeOffset T0 = new(2026, 5, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task HrAdmin_AllStores_hər_mağaza_işçisi_üçün_Submit_uğurla()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var r1 = await uc.SubmitAsync(scope, ManagerStore, Tenant, Emp, Start, End);
        var r2 = await uc.SubmitAsync(scope, OtherStore, Tenant, Emp,
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 5));

        Assert.Equal(AnnualLeaveOutcome.Ok, r1.Outcome);
        Assert.Equal(AnnualLeaveOutcome.Ok, r2.Outcome);
        Assert.Equal(2, repo.All.Count);
    }

    [Fact]
    public async Task StoreManager_ForStores_öz_mağaza_işçisi_üçün_Submit_uğurla()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var r = await uc.SubmitAsync(scope, ManagerStore, Tenant, Emp, Start, End);

        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Single(repo.All);
    }

    [Fact]
    public async Task StoreManager_başqa_mağaza_işçisi_üçün_Submit_atılır()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.SubmitAsync(scope, OtherStore, Tenant, Emp, Start, End));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("annual.submit", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        // Fail-closed: nə overlap sorğu, nə aqreqat yaradılıb
        Assert.Empty(repo.All);
    }

    [Fact]
    public async Task Approve_scope_yoxlanılır_balans_azaldılmır_uyğunsuz_scope_da()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(submitScope, ManagerStore, Tenant, Emp, Start, End);

        var managerScope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        // Başqa mağaza üçün approve — throw, balans azaldılmır
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(managerScope, OtherStore, Tenant, submitted.Request!.Id, Hr, deductedDays: 7m));
        Assert.Equal("annual.approve", ex.Operation);
        Assert.Equal(0m, repo.Consumed);

        // Öz mağaza üçün approve — uğurla
        var ok = await uc.ApproveAsync(managerScope, ManagerStore, Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);
        Assert.Equal(AnnualLeaveOutcome.Ok, ok.Outcome);
        Assert.Equal(7m, repo.Consumed);
    }

    [Fact]
    public async Task Legacy_imzalar_hələ_də_işləyir_backwards_compat()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);

        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        var approved = await uc.ApproveAsync(Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);

        Assert.Equal(AnnualLeaveOutcome.Ok, submitted.Outcome);
        Assert.Equal(AnnualLeaveOutcome.Ok, approved.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static AnnualLeaveUseCase MakeUc(Repo repo) =>
        new(repo, new StaticClock(T0, TimeTrustLevel.ServerVerified), new NoopDispatcher(), new NoopAudit(),
            TestAnnualLeave.Service(repo));

    private sealed class Repo : IAnnualLeaveRepository
    {
        public ConcurrentDictionary<Guid, AnnualLeaveRequest> All { get; } = new();
        public decimal Consumed { get; private set; }
        public decimal Restored { get; private set; }
        public Task<AnnualLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default) =>
            Task.FromResult<AnnualLeaveRequest?>(null);
        public Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default) =>
            Task.FromResult(System.Linq.Enumerable.FirstOrDefault(All.Values, r =>
                r.EmployeeId == e && r.Status == AnnualLeaveStatus.PendingApproval && r.StartDate <= en && s <= r.EndDate));
        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default)
        {
            All[r.Id] = r;
            return Task.CompletedTask;
        }
        /// <summary>
        /// Şərti keçid — REAL repo-nun predikatlı UPDATE-i ilə eyni davranış: bir sorğu
        /// YALNIZ BİR DƏFƏ qərar ala bilir. Sadəcə `true` qaytarmaq testləri paralel
        /// təsdiq yarışına qarşı KOR edərdi.
        /// <para>
        /// Yaddaşdakı aqreqat çağırandan ƏVVƏL mutasiya olunduğu üçün statusu ondan oxumaq
        /// olmur (obyekt eynidir) — ona görə qərar alınmış id-lər ayrıca saxlanılır.
        /// </para>
        /// </summary>
        public HashSet<Guid> DecidedIds { get; } = new();

        public Task<bool> TryMarkDecidedAsync(
            Guid t, AnnualLeaveRequest r, AnnualLeaveStatus expected, CancellationToken ct = default)
        {
            if (!DecidedIds.Add(r.Id)) return Task.FromResult(false);
            All[r.Id] = r;
            return Task.FromResult(true);
        }

        public Task<bool> ConsumeBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        {
            Consumed += d;
            return Task.FromResult(true);
        }
        public Task RestoreBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        {
            Restored += d;
            return Task.CompletedTask;
        }
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
