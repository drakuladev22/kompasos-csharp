using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// KPI xalları və hədiyyələr (sahibin qərarı 2026-09-28): aylıq 1C satışı → Root dərəcəsi ilə xal →
/// təsdiq; xal aydan-aya köçür; hədiyyə → «Gözləyir» → icraçı → «Göndərildi».
/// </summary>
public class KpiRewardsTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid StoreB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 9, 28, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Ceo = Guid.NewGuid();
    private static readonly Guid Seller = Guid.NewGuid();
    private static readonly Guid Seller2 = Guid.NewGuid();

    // ───────────────────────── domen: xal hesabı ─────────────────────────

    [Theory]
    [InlineData(4750, 1000, 4)]
    [InlineData(999.99, 1000, 0)]
    [InlineData(1000, 1000, 1)]
    [InlineData(12450, 100, 124)]
    [InlineData(5000, 0, 0)]      // səhv dərəcə xal YARATMIR
    [InlineData(-300, 1000, 0)]   // qaytarma ayı mənfi xal vermir
    public void Points_are_the_floor_of_sales_over_the_rate(decimal sales, decimal rate, int expected)
        => Assert.Equal(expected, MonthlySalesPoints.PointsFor(sales, rate));

    [Theory]
    [InlineData(12, 0, 12)]
    [InlineData(12, 9, 3)]
    [InlineData(12, 12, 0)]
    [InlineData(10, 12, 0)]   // satış azalıb — avtomatik xal SİLİNMİR
    public void Only_the_difference_is_awarded_on_a_repeat_approval(int computed, int already, int expected)
        => Assert.Equal(expected, MonthlySalesPoints.DeltaToAward(computed, already));

    [Fact]
    public void Ledger_reason_round_trips_to_the_month()
    {
        var reason = MonthlySalesPointsUseCase.LedgerReason(new DateOnly(2026, 9, 1), 4750m, 1000m, 4);

        Assert.StartsWith("SALES_MONTH:2026-09", reason);
        Assert.True(MonthlySalesPoints.TryParseMonth(reason, out var month));
        Assert.Equal(new DateOnly(2026, 9, 1), month);
        Assert.Equal("Sentyabr 2026", MonthlySalesPoints.MonthLabel(month));
        Assert.False(MonthlySalesPoints.TryParseMonth("Əl ilə", out _));
        Assert.False(MonthlySalesPoints.TryParseMonth(null, out _));
    }

    // ───────────────────────── domen: hədiyyə sorğusu ─────────────────────────

    [Fact]
    public void A_request_holds_points_and_announces_itself()
    {
        var r = RewardRedemption.Request(Guid.NewGuid(), Reward("Termos", 20), Seller, Now);

        Assert.Equal(RedemptionStatus.Requested, r.Status);
        Assert.Equal("Gözləyir", r.Status.ToAzLabel());
        Assert.True(r.Status.HoldsPoints());
        Assert.IsType<RewardRequestedEvent>(Assert.Single(r.CollectEvents()));
    }

    [Fact]
    public void Nobody_decides_on_their_own_request()
    {
        var r = RewardRedemption.Request(Guid.NewGuid(), Reward("Termos", 20), Seller, Now);

        Assert.Throws<SelfDecisionException>(() => r.Fulfil(Seller, Now));
        Assert.Throws<SelfDecisionException>(() => r.Approve(Seller, Now));
        Assert.Equal(RedemptionStatus.Requested, r.Status);
    }

    [Fact]
    public void Rejection_needs_a_real_reason_and_releases_the_points()
    {
        var r = RewardRedemption.Request(Guid.NewGuid(), Reward("Termos", 20), Seller, Now);

        Assert.Throws<InvalidOperationException>(() => r.Reject(Ceo, Now, "yox"));
        r.Reject(Ceo, Now, "Stokda qalmayıb, bağışlayın");

        Assert.Equal(RedemptionStatus.Rejected, r.Status);
        Assert.False(r.Status.HoldsPoints());
        Assert.Throws<InvalidOperationException>(() => r.Fulfil(Ceo, Now));
    }

    [Fact]
    public void Approved_then_sent_keeps_the_first_decider()
    {
        var other = Guid.NewGuid();
        var r = RewardRedemption.Request(Guid.NewGuid(), Reward("Termos", 20), Seller, Now);
        r.Approve(Ceo, Now);
        r.Fulfil(other, Now.AddHours(2));

        Assert.Equal(RedemptionStatus.Fulfilled, r.Status);
        Assert.Equal("Göndərildi", r.Status.ToAzLabel());
        Assert.Equal(Ceo, r.DecidedBy);
        Assert.Equal(Now.AddHours(2), r.FulfilledAt);
    }

    [Fact]
    public void Out_of_stock_or_inactive_reward_cannot_be_requested()
    {
        Assert.Throws<InvalidOperationException>(() =>
            RewardRedemption.Request(Guid.NewGuid(), Reward("Bitmiş", 10, stock: 0), Seller, Now));
        var inactive = Reward("Köhnə", 10);
        inactive.SetActive(false);
        Assert.Throws<InvalidOperationException>(() => RewardRedemption.Request(Guid.NewGuid(), inactive, Seller, Now));
    }

    // ───────────────────────── hədiyyə use-case ─────────────────────────

    [Fact]
    public async Task Seller_request_is_saved_audited_and_the_fulfillers_are_told()
    {
        var f = new RewardFixture();
        var reward = f.AddReward("Termos", 20);
        f.Redemptions.Available = 35;

        var result = await f.Redeem.RequestAsync(Tenant, Seller, reward.Id);

        Assert.Equal(RedemptionRequestOutcome.Requested, result.Outcome);
        Assert.Single(f.Redemptions.Rows);
        Assert.Contains(f.Audit.Rows, a => a.Action == "reward.requested" && a.Actor == Seller);
        var evt = Assert.IsType<RewardRequestedEvent>(Assert.Single(f.Events.Dispatched));
        Assert.Equal(20, evt.Points);
    }

    [Fact]
    public async Task Not_enough_points_writes_nothing_and_tells_nobody()
    {
        var f = new RewardFixture();
        var reward = f.AddReward("Qulaqlıq", 50);
        f.Redemptions.Available = 35;

        var result = await f.Redeem.RequestAsync(Tenant, Seller, reward.Id);

        Assert.Equal(RedemptionRequestOutcome.InsufficientPoints, result.Outcome);
        Assert.Empty(f.Redemptions.Rows);
        Assert.Empty(f.Events.Dispatched);
    }

    [Fact]
    public async Task Offer_hides_out_of_stock_rewards_and_sorts_by_price()
    {
        var f = new RewardFixture();
        f.AddReward("Bahalı", 90);
        f.AddReward("Ucuz", 10);
        f.AddReward("Bitib", 5, stock: 0);
        f.Redemptions.Available = 12;

        var view = await f.Redeem.GetMyRewardsAsync(Tenant, Seller);

        Assert.Equal(new[] { "Ucuz", "Bahalı" }, view.Offer.Select(o => o.Name));
        Assert.Equal(12, view.AvailablePoints);
    }

    [Fact]
    public async Task Fulfilment_by_the_holder_notifies_the_seller()
    {
        var f = new RewardFixture();
        var row = f.SeedRequest(Seller, StoreA);

        var outcome = await f.Redeem.FulfilAsync(Tenant, Ceo, StoreScope.AllStores(TenantScope.Create(Tenant)), row.Id);

        Assert.Equal(RedemptionDecisionOutcome.Done, outcome);
        Assert.Equal(RedemptionStatus.Fulfilled, f.Redemptions.Rows.Single().Redemption.Status);
        var evt = Assert.IsType<RewardRedemptionDecidedEvent>(Assert.Single(f.Events.Dispatched));
        Assert.Equal(RedemptionStatus.Fulfilled, evt.Status);
        Assert.Equal(Seller, evt.EmployeeId);
    }

    [Fact]
    public async Task A_decision_that_lost_the_race_is_not_announced()
    {
        var f = new RewardFixture();
        var row = f.SeedRequest(Seller, StoreA);
        f.Redemptions.LoseNextRace = true;

        var outcome = await f.Redeem.ApproveAsync(Tenant, Ceo, StoreScope.AllStores(TenantScope.Create(Tenant)), row.Id);

        Assert.Equal(RedemptionDecisionOutcome.AlreadyClosed, outcome);
        Assert.Empty(f.Events.Dispatched);
        Assert.DoesNotContain(f.Audit.Rows, a => a.Action == "reward.approved");
    }

    [Fact]
    public async Task Without_the_flag_nothing_is_decided()
    {
        var f = new RewardFixture(allow: false);
        var row = f.SeedRequest(Seller, StoreA);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Redeem.FulfilAsync(Tenant, Ceo, StoreScope.AllStores(TenantScope.Create(Tenant)), row.Id));

        Assert.Equal(RedemptionStatus.Requested, f.Redemptions.Rows.Single().Redemption.Status);
        Assert.Contains(f.Audit.Rows, a => a.Action == "reward.fulfilled.denied");
    }

    [Fact]
    public async Task Store_level_fulfiller_sees_and_decides_only_their_store()
    {
        var f = new RewardFixture();
        var mine = f.SeedRequest(Seller, StoreA);
        var theirs = f.SeedRequest(Seller2, StoreB);
        var manager = Guid.NewGuid();
        var scope = StoreScope.ForStores(TenantScope.Create(Tenant), new[] { StoreA });

        var queue = await f.Redeem.ListQueueAsync(Tenant, manager, scope);
        Assert.Equal(new[] { mine.Id }, queue.Select(q => q.Redemption.Id));

        await Assert.ThrowsAsync<StoreScopeViolationException>(() => f.Redeem.FulfilAsync(Tenant, manager, scope, theirs.Id));
        Assert.Equal(RedemptionStatus.Requested, f.Redemptions.Rows.Single(r => r.Redemption.Id == theirs.Id).Redemption.Status);
    }

    // ───────────────────────── kataloq use-case ─────────────────────────

    [Fact]
    public async Task Catalog_change_is_audited_before_and_after()
    {
        var f = new RewardFixture();
        var created = await f.Catalog.CreateAsync(Tenant, Ceo, "Termos", 20, 5);
        await f.Catalog.UpdateAsync(Tenant, Ceo, created.Id, "Termos", 25, null);

        var update = Assert.Single(f.Audit.Rows, a => a.Action == "reward.updated");
        Assert.Equal("Termos · 20 xal · stok 5 → Termos · 25 xal · stok hədsiz", update.Reason);
    }

    [Fact]
    public async Task Catalog_needs_its_own_flag()
    {
        var f = new RewardFixture(allow: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Catalog.CreateAsync(Tenant, Ceo, "Termos", 20, null));
        Assert.Empty(f.CatalogRepo.Items);
    }

    // ───────────────────────── aylıq təsdiq ─────────────────────────

    [Fact]
    public async Task Preview_uses_the_root_rate_and_marks_the_approvers_own_row()
    {
        var f = new MonthlyFixture(rate: 1000m);
        f.Source.Add(Seller, StoreA, 4750m, already: 0);
        f.Source.Add(Ceo, StoreA, 3200m, already: 0);

        var preview = await f.Uc.PreviewAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 8, 15));

        Assert.Equal(new DateOnly(2026, 8, 1), preview.MonthStart);
        Assert.Equal(1000m, preview.Rate);
        Assert.False(preview.IsCurrentMonth);
        var seller = preview.Rows.Single(r => r.Source.EmployeeId == Seller);
        Assert.Equal((4, 4, false), (seller.Computed, seller.ToAward, seller.IsSelf));
        Assert.True(preview.Rows.Single(r => r.Source.EmployeeId == Ceo).IsSelf);
    }

    [Fact]
    public async Task Approval_writes_only_the_delta_and_tells_the_seller()
    {
        var f = new MonthlyFixture(rate: 1000m);
        f.Source.Add(Seller, StoreA, 12450m, already: 9);

        var result = await f.Uc.ApproveAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 8, 1), new[] { Seller });

        Assert.Equal((1, 3), (result.EmployeesAwarded, result.PointsAwarded));
        var write = Assert.Single(f.Source.Writes);
        Assert.Equal((Seller, 3, 9), (write.Employee, write.Points, write.Expected));
        Assert.StartsWith("SALES_MONTH:2026-08", write.Reason);
        var evt = Assert.IsType<MonthlySalesPointsAwardedEvent>(Assert.Single(f.Events.Dispatched));
        Assert.Equal(3, evt.Points);
    }

    [Fact]
    public async Task Approver_cannot_award_themselves()
    {
        var f = new MonthlyFixture(rate: 1000m);
        f.Source.Add(Ceo, StoreA, 8000m, already: 0);

        var result = await f.Uc.ApproveAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 8, 1), new[] { Ceo });

        Assert.Equal(1, result.SelfBlocked);
        Assert.Empty(f.Source.Writes);
        Assert.Contains(f.Audit.Rows, a => a.Action == "points.monthly.self_blocked");
    }

    [Fact]
    public async Task A_concurrent_approval_is_not_doubled()
    {
        var f = new MonthlyFixture(rate: 1000m);
        f.Source.Add(Seller, StoreA, 5000m, already: 0);
        f.Source.RejectWrites = true;   // başqası eyni anda yazdı

        var result = await f.Uc.ApproveAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 8, 1), new[] { Seller });

        Assert.Equal((0, 1), (result.EmployeesAwarded, result.NotWritten));
        Assert.Empty(f.Events.Dispatched);
    }

    [Fact]
    public async Task Future_month_and_broken_rate_are_refused()
    {
        var f = new MonthlyFixture(rate: 1000m);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Uc.ApproveAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 10, 1), new[] { Seller }));

        var broken = new MonthlyFixture(rate: 0m);
        broken.Source.Add(Seller, StoreA, 5000m, already: 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            broken.Uc.ApproveAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 8, 1), new[] { Seller }));
        Assert.Empty(broken.Source.Writes);
    }

    [Fact]
    public async Task Store_level_approver_cannot_reach_another_store()
    {
        var f = new MonthlyFixture(rate: 1000m);
        f.Source.Add(Seller, StoreA, 5000m, already: 0);
        f.Source.Add(Seller2, StoreB, 7000m, already: 0);
        var scope = StoreScope.ForStores(TenantScope.Create(Tenant), new[] { StoreA });

        var preview = await f.Uc.PreviewAsync(Tenant, Ceo, scope, new DateOnly(2026, 8, 1));
        var result = await f.Uc.ApproveAsync(Tenant, Ceo, scope, new DateOnly(2026, 8, 1), new[] { Seller, Seller2 });

        Assert.Equal(new[] { Seller }, preview.Rows.Select(r => r.Source.EmployeeId));
        Assert.Equal(new[] { Seller }, f.Source.Writes.Select(w => w.Employee));
        Assert.Equal(1, result.NotWritten);   // Seller2 görünmür — yazılmadı, səbəbi sayılır
    }

    [Fact]
    public async Task Monthly_approval_needs_its_own_flag()
    {
        var f = new MonthlyFixture(rate: 1000m, allow: false);
        f.Source.Add(Seller, StoreA, 5000m, already: 0);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Uc.PreviewAsync(Tenant, Ceo, AllStores(), new DateOnly(2026, 8, 1)));
        Assert.Contains(f.Audit.Rows, a => a.Action == "points.monthly.preview.denied");
    }

    [Fact]
    public void The_rate_is_a_wired_root_parameter_defaulting_to_1000()
    {
        Assert.True(SystemLimitUsage.IsWired(SystemLimitKey.SalesPointsCurrencyPerPoint));
        Assert.Equal("1000", DefaultLimits.Get(SystemLimitKey.SalesPointsCurrencyPerPoint));
        var p = Assert.Single(KompasOS.Core.Domain.RootControl.RootControlCatalog.All,
            x => x.Key == "SALES_POINTS_CURRENCY_PER_POINT");
        Assert.Equal("1000", p.DefaultRaw);
    }

    // ───────────────────────── qoşqular ─────────────────────────

    private static StoreScope AllStores() => StoreScope.AllStores(TenantScope.Create(Tenant));

    private static Reward Reward(string name, int cost, int? stock = null)
        => new(Guid.NewGuid(), Tenant, name, cost, stock, isActive: true, Now);

    private sealed class RewardFixture
    {
        public RewardFixture(bool allow = true)
        {
            Permissions = new FlagPermissions(allow);
            Redeem = new RewardRedemptionUseCase(CatalogRepo, Redemptions, Permissions, Clock, Audit, Events);
            Catalog = new RewardCatalogUseCase(CatalogRepo, Permissions, Clock, Audit);
        }

        public FakeCatalog CatalogRepo { get; } = new();
        public FakeRedemptions Redemptions { get; } = new();
        public FlagPermissions Permissions { get; }
        public FixedClock Clock { get; } = new(Now);
        public DetailAudit Audit { get; } = new();
        public RecordingEvents Events { get; } = new();
        public RewardRedemptionUseCase Redeem { get; }
        public RewardCatalogUseCase Catalog { get; }

        public Reward AddReward(string name, int cost, int? stock = null)
        {
            var r = KpiRewardsTests.Reward(name, cost, stock);
            CatalogRepo.Items.Add(r);
            return r;
        }

        public RewardRedemption SeedRequest(Guid employee, Guid store)
        {
            var r = RewardRedemption.Request(Guid.NewGuid(), AddReward("Termos", 20), employee, Now);
            r.DiscardEvents();
            Redemptions.Rows.Add(new RedemptionQueueRow(r, "İşçi", store, "Filial"));
            return r;
        }
    }

    private sealed class MonthlyFixture
    {
        public MonthlyFixture(decimal rate, bool allow = true)
        {
            Uc = new MonthlySalesPointsUseCase(Source, new RateLimits(rate), new FlagPermissions(allow),
                new FixedClock(Now), Audit, Events);
        }

        public FakeMonthlySource Source { get; } = new();
        public DetailAudit Audit { get; } = new();
        public RecordingEvents Events { get; } = new();
        public MonthlySalesPointsUseCase Uc { get; }
    }

    private sealed class FakeCatalog : IRewardCatalogRepository
    {
        public List<Reward> Items { get; } = new();

        public Task<IReadOnlyList<Reward>> ListAsync(TenantScope scope, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Reward>>(Items.Where(r => includeInactive || r.IsActive).ToList());

        public Task<Reward?> GetAsync(TenantScope scope, Guid rewardId, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(r => r.Id == rewardId));

        public Task SaveAsync(TenantScope scope, Reward reward, CancellationToken ct = default)
        {
            if (!Items.Contains(reward)) Items.Add(reward);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRedemptions : IRewardRedemptionRepository
    {
        public List<RedemptionQueueRow> Rows { get; } = new();
        public int Available { get; set; }
        public bool LoseNextRace { get; set; }

        public Task<RedemptionInsertOutcome> TryInsertAsync(TenantScope scope, RewardRedemption redemption, CancellationToken ct = default)
        {
            if (Available < redemption.PointsSpent) return Task.FromResult(RedemptionInsertOutcome.InsufficientPoints);
            Rows.Add(new RedemptionQueueRow(redemption, "İşçi", StoreA, "Filial"));
            Available -= redemption.PointsSpent;
            return Task.FromResult(RedemptionInsertOutcome.Inserted);
        }

        public Task<RedemptionQueueRow?> GetAsync(TenantScope scope, Guid redemptionId, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(r => r.Redemption.Id == redemptionId));

        public Task<IReadOnlyList<RewardRedemption>> ListForEmployeeAsync(TenantScope scope, Guid employeeId, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RewardRedemption>>(
                Rows.Select(r => r.Redemption).Where(r => r.EmployeeId == employeeId).ToList());

        public Task<IReadOnlyList<RedemptionQueueRow>> ListOpenAsync(TenantScope scope, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RedemptionQueueRow>>(
                Rows.Where(r => r.Redemption.Status is RedemptionStatus.Requested or RedemptionStatus.Approved).ToList());

        public Task<bool> TryMarkDecidedAsync(TenantScope scope, RewardRedemption redemption, RedemptionStatus expectedPrevious, CancellationToken ct = default)
        {
            if (LoseNextRace) { LoseNextRace = false; return Task.FromResult(false); }
            return Task.FromResult(true);   // aqreqat eyni obyektdir — vəziyyəti artıq dəyişib
        }

        public Task<int> AvailablePointsAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(Available);
    }

    private sealed class FakeMonthlySource : IMonthlySalesPointsSource
    {
        private readonly List<MonthlySalesRow> _rows = new();
        public List<(Guid Employee, int Points, int Expected, string Reason)> Writes { get; } = new();
        public bool RejectWrites { get; set; }

        public void Add(Guid employee, Guid store, decimal sales, int already)
            => _rows.Add(new MonthlySalesRow(employee, "İşçi", store, "Filial", sales, 3, already));

        public Task<MonthlySalesSnapshot> ListAsync(TenantScope scope, DateOnly monthStart, CancellationToken ct = default)
            => Task.FromResult(new MonthlySalesSnapshot(_rows.ToList(), 2, 1500m));

        public Task<bool> TryAwardAsync(TenantScope scope, Guid employeeId, DateOnly monthStart, int points,
            int expectedAlreadyAwarded, string reason, CancellationToken ct = default)
        {
            if (RejectWrites) return Task.FromResult(false);
            Writes.Add((employeeId, points, expectedAlreadyAwarded, reason));
            return Task.FromResult(true);
        }
    }

    private sealed class FlagPermissions : IPermissionService
    {
        private readonly bool _allow;
        public FlagPermissions(bool allow) => _allow = allow;

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(_allow);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class RateLimits : ISystemLimits
    {
        private readonly decimal _rate;
        public RateLimits(decimal rate) => _rate = rate;

        [Obsolete("test")]
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
            => new(DefaultLimits.Get(key) ?? string.Empty);
        [Obsolete("test")]
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default) => new(0);
        [Obsolete("test")]
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
            => new(key == SystemLimitKey.SalesPointsCurrencyPerPoint ? _rate : 0m);
        [Obsolete("test")]
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default) => new(false);
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class DetailAudit : IAuditLog
    {
        public List<(string Action, Guid? Actor, Guid? Entity, string? Reason)> Rows { get; } = new();

        [Obsolete("test")]
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default)
        {
            Rows.Add((action, subjectId, null, null));
            return Task.CompletedTask;
        }

        public Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, CancellationToken cancellationToken = default)
        {
            Rows.Add((action, subjectId, null, null));
            return Task.CompletedTask;
        }

        public Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope,
            Guid? entityId, string? reason, CancellationToken cancellationToken = default)
        {
            Rows.Add((action, subjectId, entityId, reason));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingEvents : IDomainEventDispatcher
    {
        public List<IDomainEvent> Dispatched { get; } = new();

        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken = default)
        {
            Dispatched.AddRange(events);
            return Task.CompletedTask;
        }
    }
}
