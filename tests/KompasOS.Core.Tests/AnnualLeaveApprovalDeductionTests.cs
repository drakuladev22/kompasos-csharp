using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

#pragma warning disable CS0618

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-28 — təsdiq anında balansdan çıxılan gün sayı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ApproveAsync</c> <c>deductedDays</c>-i çağırandan alıb heç bir
/// yoxlamadan balansdan çıxarırdı. Sistem sorğunun tarix aralığına BAXMIRDI — 2 günlük
/// məzuniyyət üçün 200 gün yazmaq (və ya heç nə yazmamaq) tamamilə mümkün idi.
/// </para>
/// </summary>
public class AnnualLeaveApprovalDeductionTests
{
    private static readonly Guid Tenant = new("cccccccc-2222-2222-2222-000000000028");
    private static readonly Guid Emp = new("dddddddd-2222-2222-2222-000000000028");
    private static readonly Guid Hr = new("eeeeeeee-2222-2222-2222-000000000028");
    private static readonly Guid Store = new("ffffffff-2222-2222-2222-000000000028");

    // 1–10 aprel 2026: çərşənbə → cümə. 4–5 aprel həftəsonu → 8 iş günü, 10 təqvim günü.
    private static readonly DateOnly Start = new(2026, 4, 1);
    private static readonly DateOnly End = new(2026, 4, 10);
    private static readonly DateTimeOffset T0 = new(2026, 3, 15, 8, 0, 0, TimeSpan.Zero);

    /// <summary>Gün sayı verilmirsə aralıqdan HESABLANIR — bu, adi yoldur.</summary>
    [Fact]
    public async Task Approve_without_a_day_count_deducts_the_computed_working_days()
    {
        var (uc, repo) = Make();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(scope, Store, Tenant, Emp, Start, End);

        var r = await uc.ApproveAsync(scope, Store, Tenant, submitted.Request!.Id, Hr);

        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Equal(8m, repo.Consumed);
        Assert.Equal(8m, r.Request!.DeductedDays);
    }

    /// <summary>Rejim CALENDAR_DAYS olanda eyni aralıq 10 gün çıxarır — parametr oxunur.</summary>
    [Fact]
    public async Task Calendar_mode_deducts_every_day_in_the_range()
    {
        var (uc, repo) = Make(new TestAnnualLeave.OverrideLimits(
            (SystemLimitKey.AnnualLeaveDayCountMode, "CALENDAR_DAYS")));
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(scope, Store, Tenant, Emp, Start, End);

        await uc.ApproveAsync(scope, Store, Tenant, submitted.Request!.Id, Hr);

        Assert.Equal(10m, repo.Consumed);
    }

    /// <summary>Yarım gün / qismən istifadə üçün HR daha AZ gün yaza bilər.</summary>
    [Fact]
    public async Task Hr_may_deduct_fewer_days_than_the_range()
    {
        var (uc, repo) = Make();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(scope, Store, Tenant, Emp, Start, End);

        var r = await uc.ApproveAsync(scope, Store, Tenant, submitted.Request!.Id, Hr, deductedDays: 4.5m);

        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Equal(4.5m, repo.Consumed);
    }

    /// <summary>
    /// Aralığın izah etdiyindən ÇOX gün yazmaq rədd edilir — və balansa TOXUNULMUR.
    /// Səssiz kiçiltmə HR-ə «təsdiqlədim» deyib fərqli rəqəm yazardı.
    /// </summary>
    [Fact]
    public async Task Deducting_more_than_the_range_is_rejected_and_the_balance_is_untouched()
    {
        var (uc, repo) = Make();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(scope, Store, Tenant, Emp, Start, End);

        var r = await uc.ApproveAsync(scope, Store, Tenant, submitted.Request!.Id, Hr, deductedDays: 200m);

        Assert.Equal(AnnualLeaveOutcome.DeductionExceedsRange, r.Outcome);
        Assert.Equal(0m, repo.Consumed);
        Assert.Equal(AnnualLeaveStatus.PendingApproval, r.Request!.Status);
    }

    [Fact]
    public async Task Negative_day_count_is_rejected()
    {
        var (uc, repo) = Make();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(scope, Store, Tenant, Emp, Start, End);

        var r = await uc.ApproveAsync(scope, Store, Tenant, submitted.Request!.Id, Hr, deductedDays: -3m);

        Assert.Equal(AnnualLeaveOutcome.DeductionExceedsRange, r.Outcome);
        Assert.Equal(0m, repo.Consumed);
    }

    /// <summary>
    /// Rədd edilən gün sayı AUDİT-ə yazılır — «HR 200 gün yazmağa cəhd etdi» izsiz qalmır.
    /// </summary>
    [Fact]
    public async Task Rejected_day_count_is_written_to_the_audit_log()
    {
        var audit = new RecordingAudit();
        var (uc, _) = Make(audit: audit);
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var submitted = await uc.SubmitAsync(scope, Store, Tenant, Emp, Start, End);

        await uc.ApproveAsync(scope, Store, Tenant, submitted.Request!.Id, Hr, deductedDays: 200m);

        Assert.Contains(audit.Actions, a => a.StartsWith("annual.approve.deduction_out_of_range", StringComparison.Ordinal));
    }

    // ─────────────── qoşqu ───────────────

    private static (AnnualLeaveUseCase Uc, Repo Repo) Make(
        ISystemLimits? limits = null, RecordingAudit? audit = null)
    {
        var repo = new Repo();
        var uc = new AnnualLeaveUseCase(
            repo, new FixedClock(T0), new NoopEvents(), audit ?? new RecordingAudit(),
            TestAnnualLeave.Service(repo, limits));
        return (uc, repo);
    }

    private sealed class Repo : IAnnualLeaveRepository
    {
        public ConcurrentDictionary<Guid, AnnualLeaveRequest> All { get; } = new();
        public decimal Consumed { get; private set; }

        public Task<AnnualLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default)
            => Task.FromResult<AnnualLeaveRequest?>(null);
        public Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default)
            => Task.FromResult(System.Linq.Enumerable.FirstOrDefault(All.Values, r =>
                r.EmployeeId == e && r.Status == AnnualLeaveStatus.PendingApproval && r.StartDate <= en && s <= r.EndDate));
        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default)
        { All[r.Id] = r; return Task.CompletedTask; }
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
        { Consumed += d; return Task.FromResult(true); }
        public Task RestoreBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        { Consumed -= d; return Task.CompletedTask; }
        public Task<AnnualLeaveBalance?> GetBalanceAsync(Guid t, Guid e, int y, CancellationToken ct = default)
            => Task.FromResult<AnnualLeaveBalance?>(null);
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }
}

#pragma warning restore CS0618
