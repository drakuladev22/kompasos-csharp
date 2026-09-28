using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Kiosk;
using KompasOS.UI.ViewModels.Rewards;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// KPI xalları və hədiyyələr — ekran qatı (sahibin qərarı 2026-09-28). Satıcı hədiyyəni
/// kabinetdən istəyir və «Gözləyir / Göndərildi» görür; icraçı sətir-üstü düymə ilə qərar verir;
/// təsdiqləyən aylıq xalı seçib yazır.
/// </summary>
public class KpiRewardsScreensTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Seller = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset Now = new(2026, 9, 28, 10, 0, 0, TimeSpan.Zero);

#pragma warning disable CS0618 // test scope-u
    private static KioskHomeContext SellerContext =>
        new(TenantScope.ForTests(Tenant), Seller, Store, EarnsSalesPoints: true);
#pragma warning restore CS0618

    // ───────────────────────── satıcı ─────────────────────────

    [Fact]
    public async Task Seller_opens_rewards_and_sees_offers_and_own_statuses()
    {
        var termos = NewReward("Termos", 20);
        var sent = RewardRedemption.Reconstitute(Guid.NewGuid(), Tenant, termos.Id, Seller, 20, "Termos",
            RedemptionStatus.Fulfilled, Now.AddDays(-3), Guid.NewGuid(), Now.AddDays(-2), null, Now.AddDays(-1));
        var actions = new RewardActions(new MyRewardsView(35, new[] { termos, NewReward("Qulaqlıq", 50) }, new[] { sent }));
        var vm = new EmployeeHomeViewModel { Context = SellerContext, Actions = actions };

        await vm.ToggleRewardsCommand.ExecuteAsync(null);

        Assert.True(vm.IsRewardsOpen);
        Assert.Equal(new[] { true, false }, vm.RewardOffers.Select(o => o.CanAfford));
        Assert.Equal("Göndərildi", Assert.Single(vm.RewardRequests).StatusLabel);
        Assert.Contains("35", vm.RewardsStatus);
    }

    [Fact]
    public async Task Declining_the_confirmation_requests_nothing()
    {
        var termos = NewReward("Termos", 20);
        var actions = new RewardActions(new MyRewardsView(35, new[] { termos }, Array.Empty<RewardRedemption>()));
        var vm = new EmployeeHomeViewModel { Context = SellerContext, Actions = actions, ConfirmPrompt = (_, _) => false };

        await vm.RequestRewardCommand.ExecuteAsync(RewardOfferRow.From(termos, 35));

        Assert.Empty(actions.Requested);
    }

    [Fact]
    public async Task Request_goes_for_the_clicked_row_and_shows_pending()
    {
        var termos = NewReward("Termos", 20);
        var actions = new RewardActions(new MyRewardsView(35, new[] { NewReward("Başqa", 5), termos }, Array.Empty<RewardRedemption>()));
        var vm = new EmployeeHomeViewModel { Context = SellerContext, Actions = actions, ConfirmPrompt = (_, _) => true };

        await vm.RequestRewardCommand.ExecuteAsync(RewardOfferRow.From(termos, 35));

        Assert.Equal(new[] { termos.Id }, actions.Requested);
        Assert.Contains("Gözləyir", vm.ActionStatus, StringComparison.Ordinal);
        Assert.True(vm.IsRewardsOpen);
    }

    [Fact]
    public async Task Non_selling_role_gets_no_rewards_section()
    {
#pragma warning disable CS0618
        var ctx = new KioskHomeContext(TenantScope.ForTests(Tenant), Seller, Store, EarnsSalesPoints: false);
#pragma warning restore CS0618
        var actions = new RewardActions(new MyRewardsView(0, Array.Empty<Reward>(), Array.Empty<RewardRedemption>()));
        var vm = new EmployeeHomeViewModel { Context = ctx, Actions = actions };

        await vm.ToggleRewardsCommand.ExecuteAsync(null);

        Assert.False(vm.IsRewardsOpen);
        Assert.Equal(0, actions.ViewCalls);
    }

    [Fact]
    public void Rejected_request_shows_the_reason()
    {
        var r = RewardRedemption.Reconstitute(Guid.NewGuid(), Tenant, Guid.NewGuid(), Seller, 20, "Termos",
            RedemptionStatus.Rejected, Now, Guid.NewGuid(), Now, "Stokda qalmayıb", null);

        var row = RewardRequestRow.From(r);

        Assert.Equal("Rədd edildi", row.StatusLabel);
        Assert.Equal("Səbəb: Stokda qalmayıb", row.Note);
    }

    // ───────────────────────── icraçı ─────────────────────────

    [Fact]
    public void Own_request_has_no_decision_buttons_and_approve_is_only_for_pending()
    {
        var viewer = Guid.NewGuid();
        var own = QueueRow(viewer, RedemptionStatus.Requested);
        var approved = QueueRow(Seller, RedemptionStatus.Approved);
        var pending = QueueRow(Seller, RedemptionStatus.Requested);

        Assert.False(new RewardRequestQueueRow(own, viewer).CanDecide);
        Assert.False(new RewardRequestQueueRow(approved, viewer).CanApprove);
        Assert.True(new RewardRequestQueueRow(approved, viewer).CanDecide);
        Assert.True(new RewardRequestQueueRow(pending, viewer).CanApprove);
    }

    [Fact]
    public async Task Cancelled_reject_reason_decides_nothing()
    {
        var repo = new QueueRepo();
        repo.Rows.Add(QueueRow(Seller, RedemptionStatus.Requested));
        var vm = new RewardRequestsViewModel(UseCase(repo), new Actor(), NullLogger<RewardRequestsViewModel>.Instance)
        {
            ReasonPrompt = (_, _, _) => null,
        };
        await vm.LoadAsync();

        await vm.RejectCommand.ExecuteAsync(vm.Requests.Single());

        Assert.Equal(0, repo.Decisions);
        Assert.Equal(RedemptionStatus.Requested, repo.Rows.Single().Redemption.Status);
    }

    [Fact]
    public async Task Fulfil_marks_the_clicked_row_sent()
    {
        var repo = new QueueRepo();
        repo.Rows.Add(QueueRow(Seller, RedemptionStatus.Requested));
        repo.Rows.Add(QueueRow(Seller, RedemptionStatus.Requested));
        var vm = new RewardRequestsViewModel(UseCase(repo), new Actor(), NullLogger<RewardRequestsViewModel>.Instance);
        await vm.LoadAsync();
        var second = vm.Requests[1];

        await vm.FulfilCommand.ExecuteAsync(second);

        Assert.Equal(RedemptionStatus.Fulfilled, repo.Rows.Single(r => r.Redemption.Id == second.Id).Redemption.Status);
        Assert.Equal(RedemptionStatus.Requested, repo.Rows.First(r => r.Redemption.Id != second.Id).Redemption.Status);
        Assert.Contains("göndərildi", vm.StatusMessage, StringComparison.Ordinal);
    }

    // ───────────────────────── kataloq ─────────────────────────

    [Theory]
    [InlineData("", "20", "", false)]
    [InlineData("Termos", "0", "", false)]
    [InlineData("Termos", "iyirmi", "", false)]
    [InlineData("Termos", "20", "-1", false)]
    [InlineData("Termos", "20", "", true)]
    [InlineData("Termos", "20", "5", true)]
    public void Catalog_form_reads_numbers_before_the_domain_sees_them(string name, string cost, string stock, bool ok)
    {
        var vm = new RewardCatalogViewModel(
            new RewardCatalogUseCase(new NoCatalog(), new AllowPerms(), new Clock(), new NoAudit()),
            new Actor(), NullLogger<RewardCatalogViewModel>.Instance)
        {
            FormName = name, FormCost = cost, FormStock = stock,
        };

        Assert.Equal(ok, vm.TryReadForm(out _, out _, out _, out var problem));
        Assert.Equal(ok, problem.Length == 0);
    }

    // ───────────────────────── aylıq xal ─────────────────────────

    [Fact]
    public void Month_list_defaults_to_the_closed_previous_month()
    {
        var vm = MonthlyVm();
        vm.FillMonths(new DateOnly(2026, 9, 28));

        Assert.Equal(new DateOnly(2026, 8, 1), vm.SelectedMonth!.Start);
        Assert.Equal("Sentyabr 2026 (cari)", vm.Months[0].Label);
        Assert.Equal(12, vm.Months.Count);
    }

    [Fact]
    public void Own_row_and_fully_awarded_rows_cannot_be_selected()
    {
        var vm = MonthlyVm();
        var me = Guid.NewGuid();
        vm.Apply(new MonthlySalesPreview(new DateOnly(2026, 8, 1), false, 1000m, new[]
        {
            Row(Seller, 5000m, computed: 5, toAward: 5, self: false),
            Row(me, 3000m, computed: 3, toAward: 3, self: true),
            Row(Guid.NewGuid(), 2000m, computed: 2, toAward: 0, self: false),
        }, 2, 1500m));

        vm.SelectAllCommand.Execute(null);

        Assert.Equal(new[] { true, false, false }, vm.Rows.Select(r => r.IsSelected));
        Assert.Equal("Seçilib: 1 işçi · 5 xal", vm.SelectionSummary);
        Assert.Contains("1000 AZN satış = 1 xal", vm.RateText, StringComparison.Ordinal);
        Assert.NotNull(vm.ReviewQueueText);
    }

    [Fact]
    public void Approval_summary_explains_every_skipped_person()
    {
        var text = MonthlySalesPointsViewModel.Describe(new MonthlyApprovalResult(3, 17, 1, 2, 1));

        Assert.Contains("3 işçiyə cəmi 17 xal", text, StringComparison.Ordinal);
        Assert.Contains("1 işçi yazılmadı", text, StringComparison.Ordinal);
        Assert.Contains("Öz xalınızı", text, StringComparison.Ordinal);
    }

    // ───────────────────────── qoşqular ─────────────────────────

    private static Reward NewReward(string name, int cost) => new(Guid.NewGuid(), Tenant, name, cost, null, true, Now);

    private static RedemptionQueueRow QueueRow(Guid employee, RedemptionStatus status)
    {
        var r = RewardRedemption.Reconstitute(Guid.NewGuid(), Tenant, Guid.NewGuid(), employee, 20, "Termos",
            status, Now, null, null, null, null);
        return new RedemptionQueueRow(r, "Satıcı", Store, "Filial");
    }

    private static MonthlySalesPreviewRow Row(Guid employee, decimal sales, int computed, int toAward, bool self)
        => new(new MonthlySalesRow(employee, "İşçi", Store, "Filial", sales, 4, computed - toAward), computed, toAward, self);

    private static MonthlySalesPointsViewModel MonthlyVm() => new(
        new MonthlySalesPointsUseCase(new NoMonthly(), new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            new AllowPerms(), new Clock(), new NoAudit(), new NoEvents()),
        new Actor(), NullLogger<MonthlySalesPointsViewModel>.Instance);

    private static RewardRedemptionUseCase UseCase(QueueRepo repo)
        => new(new NoCatalog(), repo, new AllowPerms(), new Clock(), new NoAudit(), new NoEvents());

    private sealed class RewardActions : IEmployeeSelfServiceActions
    {
        private readonly MyRewardsView _view;
        public RewardActions(MyRewardsView view) => _view = view;
        public List<Guid> Requested { get; } = new();
        public int ViewCalls { get; private set; }

        public Task<MyRewardsView> GetMyRewardsAsync(TenantScope tenant, Guid employeeId, CancellationToken ct = default)
        {
            ViewCalls++;
            return Task.FromResult(_view);
        }

        public Task<string> RequestRewardAsync(TenantScope tenant, Guid employeeId, Guid rewardId, CancellationToken ct = default)
        {
            Requested.Add(rewardId);
            return Task.FromResult("«Termos» istəndi — vəziyyət: Gözləyir. 20 xal bloklandı.");
        }

        public Task<string> RequestAnnualLeaveAsync(TenantScope t, Guid s, Guid e, DateOnly a, DateOnly b, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> ClaimOpenShiftAsync(TenantScope t, Guid s, Guid p, Guid e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> ReleaseOpenShiftAsync(TenantScope t, Guid s, Guid p, Guid e, string r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> SubmitTaskEvidenceAsync(TenantScope t, Guid s, Guid k, Guid e, string v, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> WithdrawTransferAsync(TenantScope t, Guid s, Guid r, Guid e, string x, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(Guid Id, string Name)>> ListTransferDestinationsAsync(TenantScope t, Guid s, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> RequestTransferAsync(TenantScope t, Guid f, Guid to, Guid e, string r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PointsDetailRow>> ListOwnPointsAsync(TenantScope t, Guid e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> LeaveHandoffNoteAsync(TenantScope t, Guid s, Guid e, string n, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> AcknowledgeHandoffNoteAsync(TenantScope t, Guid s, Guid n, Guid e, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class QueueRepo : IRewardRedemptionRepository
    {
        public List<RedemptionQueueRow> Rows { get; } = new();
        public int Decisions { get; private set; }

        public Task<RedemptionInsertOutcome> TryInsertAsync(TenantScope scope, RewardRedemption redemption, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RedemptionQueueRow?> GetAsync(TenantScope scope, Guid redemptionId, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(r => r.Redemption.Id == redemptionId));
        public Task<IReadOnlyList<RewardRedemption>> ListForEmployeeAsync(TenantScope scope, Guid employeeId, int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RedemptionQueueRow>> ListOpenAsync(TenantScope scope, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RedemptionQueueRow>>(
                Rows.Where(r => r.Redemption.Status is RedemptionStatus.Requested or RedemptionStatus.Approved).ToList());
        public Task<bool> TryMarkDecidedAsync(TenantScope scope, RewardRedemption redemption, RedemptionStatus expectedPrevious, CancellationToken ct = default)
        {
            Decisions++;
            return Task.FromResult(true);
        }
        public Task<int> AvailablePointsAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class NoCatalog : IRewardCatalogRepository
    {
        public Task<IReadOnlyList<Reward>> ListAsync(TenantScope scope, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Reward>>(Array.Empty<Reward>());
        public Task<Reward?> GetAsync(TenantScope scope, Guid rewardId, CancellationToken ct = default) => Task.FromResult<Reward?>(null);
        public Task SaveAsync(TenantScope scope, Reward reward, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoMonthly : IMonthlySalesPointsSource
    {
        public Task<MonthlySalesSnapshot> ListAsync(TenantScope scope, DateOnly monthStart, CancellationToken ct = default)
            => Task.FromResult(new MonthlySalesSnapshot(Array.Empty<MonthlySalesRow>(), 0, 0m));
        public Task<bool> TryAwardAsync(TenantScope scope, Guid employeeId, DateOnly monthStart, int points, int expectedAlreadyAwarded, string reason, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    private sealed class Actor : ICurrentActorContext
    {
        public Guid ActorId { get; set; } = Guid.Parse("44444444-4444-4444-4444-444444444444");
        public SystemRole ActorRole { get; set; } = SystemRole.Ceo;
        public TenantScope CurrentScope { get; } = TenantScope.Create(Tenant);
        public TenantScope ActingScope => CurrentScope;
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;
        public event EventHandler? AuthChanged { add { } remove { } }
        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    private sealed class AllowPerms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
