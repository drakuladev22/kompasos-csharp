#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 3 — <see cref="ShiftSwapUseCase"/>-in Python <c>shift_scheduling.py</c>-dən gələn
/// qaydaları:
/// <list type="bullet">
///   <item>keçmiş tarixə / <c>SHIFT_SWAP_MAX_LEAD_DAYS</c>-dan uzağa sorğu göndərilmir</item>
///   <item>eyni tarix üçün İKİNCİ açıq sorğu yaranmır</item>
///   <item><c>SHIFT_SWAP</c> Feature Toggle YALNIZ yeni sorğunu bloklayır — gözləyən sorğular
///         axınını tamamlayır (retroaktiv təsir yoxdur)</item>
///   <item>təsdiq Shift Matrix-i ORTAQ <see cref="ShiftPlanningUseCase.ApplyAssignmentAsync"/>
///         funksiyası ilə yeniləyir; iş rejimi verilməyibsə gün istirahət olur</item>
///   <item>təsdiq/rədd <c>can_approve_shift_swap</c> tələb edir; menecer qeydi isə
///         <c>can_fill_daily_attendance</c> ilə gəlir və STATUSU DƏYİŞMİR</item>
/// </list>
/// </summary>
public class ShiftSwapPlanningIntegrationTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Approver = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Manager = new("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Store = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid WorkMode = new("66666666-6666-6666-6666-666666666666");
    private static readonly DateOnly Target = new(2026, 4, 6);
    private static readonly DateTimeOffset T0 = new(2026, 4, 1, 9, 0, 0, TimeSpan.Zero);
    private const string Reason = "sabah həkimə getməliyəm";

    private static TenantScope Scope => TenantScope.ForTests(Tenant);
    private static StoreScope HrScope => StoreScope.AllStores(Scope);

    // ─────────────────────────── SUBMIT QAPILARI ─────────────────────────── //

    [Fact]
    public async Task Submit_Past_Date_Rejected()
    {
        var f = new Fixture();
        var r = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target.AddDays(-30), Reason);
        Assert.Equal(ShiftSwapOutcome.PastDate, r.Outcome);
        Assert.Null(r.Request);
    }

    [Fact]
    public async Task Submit_Beyond_Lead_Window_Rejected()
    {
        var f = new Fixture();
        f.Limits.Set(SystemLimitKey.ShiftSwapMaxLeadDays, "2");   // ROOT parametri ÇAĞIRIŞ ANINDA oxunur

        var r = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);   // 5 gün irəli

        Assert.Equal(ShiftSwapOutcome.LeadWindowExceeded, r.Outcome);
    }

    [Fact]
    public async Task Submit_Within_Lead_Window_Accepted()
    {
        var f = new Fixture();
        f.Limits.Set(SystemLimitKey.ShiftSwapMaxLeadDays, "5");   // sərhəd DAXİLDİR (>, >= deyil)

        var r = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task Submit_Second_Open_Request_For_Same_Date_Rejected()
    {
        var f = new Fixture();
        var first = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);
        Assert.Equal(ShiftSwapOutcome.Ok, first.Outcome);

        var second = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        Assert.Equal(ShiftSwapOutcome.DuplicateOpenRequest, second.Outcome);
    }

    [Fact]
    public async Task Submit_Blocked_When_Module_Toggle_Off()
    {
        var f = new Fixture();
        f.Toggles.Set(ShiftSwapUseCase.ShiftSwapModuleKey, false);

        var r = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        Assert.Equal(ShiftSwapOutcome.ModuleDisabled, r.Outcome);
    }

    [Fact]
    public async Task Module_Toggle_Off_Does_Not_Block_Pending_Decision()
    {
        // RETROAKTİV TƏSİR QAYDASI: modul sonradan söndürülsə də mövcud gözləyən sorğu
        // öz axınını normal tamamlayır — yoxlama YALNIZ Submit-dədir.
        var f = new Fixture();
        var submitted = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);
        f.Toggles.Set(ShiftSwapUseCase.ShiftSwapModuleKey, false);

        var decided = await f.Swap.ApproveAsync(HrScope, Tenant, submitted.Request!.Id, Approver);

        Assert.Equal(ShiftSwapOutcome.Ok, decided.Outcome);
    }

    // ─────────────────────────── TƏSDİQ → ORTAQ YAZMA FUNKSİYASI ─────────────── //

    [Fact]
    public async Task Approve_Without_Requested_Mode_Marks_Day_As_Off_Day()
    {
        var f = new Fixture();
        var submitted = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        var decided = await f.Swap.ApproveAsync(HrScope, Tenant, submitted.Request!.Id, Approver);

        Assert.Equal(ShiftSwapOutcome.Ok, decided.Outcome);
        Assert.Equal(SwapStatus.Approved, decided.Request!.Status);

        // Matris ORTAQ funksiya ilə yeniləndi — mənbə audit üçün SHIFT_SWAP-dır.
        var row = await f.Shifts.GetAssignmentAsync(Scope, Emp, Target);
        Assert.NotNull(row);
        Assert.True(row!.IsOffDay);
        Assert.Null(row.WorkModeId);
        Assert.Equal(ShiftSource.ShiftSwap, row.Source);
        Assert.Equal(Approver, row.AssignedBy);

        Assert.NotNull(decided.Change);
        Assert.Same(row, decided.Change!.Assignment);
    }

    [Fact]
    public async Task Approve_With_Requested_Mode_Writes_Work_Day()
    {
        var f = new Fixture();
        var submitted = await f.Swap.SubmitAsync(
            HrScope, Tenant, Emp, Target, Reason, requestedModeId: WorkMode, storeId: Store);

        await f.Swap.ApproveAsync(HrScope, Tenant, submitted.Request!.Id, Approver);

        var row = await f.Shifts.GetAssignmentAsync(Scope, Emp, Target);
        Assert.NotNull(row);
        Assert.False(row!.IsOffDay);
        Assert.Equal(WorkMode, row.WorkModeId);
        Assert.Equal(ShiftSource.ShiftSwap, row.Source);
    }

    [Fact]
    public async Task Approve_Surfaces_Matrix_Conflicts_Without_Blocking()
    {
        var f = new Fixture();
        f.AnnualLeave.SetApproved(Emp, Target.AddDays(-1), Target.AddDays(1));
        var submitted = await f.Swap.SubmitAsync(
            HrScope, Tenant, Emp, Target, Reason, requestedModeId: WorkMode);

        var decided = await f.Swap.ApproveAsync(HrScope, Tenant, submitted.Request!.Id, Approver);

        Assert.Equal(ShiftSwapOutcome.Ok, decided.Outcome);
        Assert.True(decided.Change!.HasConflicts);
        Assert.Contains(decided.Change.Conflicts,
            c => c.Kind == ScheduleConflictKind.ApprovedAnnualLeaveOverlap);
    }

    // ─────────────────────────── SƏLAHİYYƏT QAPILARI ─────────────────────────── //

    [Fact]
    public async Task Approve_Without_ApproveSwap_Flag_Is_Denied()
    {
        var f = new Fixture(grantApprover: false);
        var submitted = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        var decided = await f.Swap.ApproveAsync(HrScope, Tenant, submitted.Request!.Id, Approver);

        Assert.Equal(ShiftSwapOutcome.PermissionDenied, decided.Outcome);
        Assert.Equal(SwapStatus.PendingApproval, decided.Request!.Status);
        // Fail-closed: matris toxunulmadı.
        Assert.Null(await f.Shifts.GetAssignmentAsync(Scope, Emp, Target));
    }

    [Fact]
    public async Task Reject_Without_ApproveSwap_Flag_Is_Denied()
    {
        var f = new Fixture(grantApprover: false);
        var submitted = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        var decided = await f.Swap.RejectAsync(Tenant, submitted.Request!.Id, Approver, "uyğun deyil, rədd edildi");

        Assert.Equal(ShiftSwapOutcome.PermissionDenied, decided.Outcome);
        Assert.Equal(SwapStatus.PendingApproval, decided.Request!.Status);
    }

    [Fact]
    public async Task ManagerNote_Requires_FillDailyAttendance_And_Never_Changes_Status()
    {
        var f = new Fixture();
        var submitted = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);

        var denied = await f.Swap.AttachManagerNoteAsync(Tenant, submitted.Request!.Id, Manager, "tövsiyəm var");
        Assert.Equal(ShiftSwapOutcome.PermissionDenied, denied.Outcome);
        Assert.Null(denied.Request!.ManagerNote);

        f.Permissions.Grant(Manager, Permission.CanFillDailyAttendance);
        var ok = await f.Swap.AttachManagerNoteAsync(Tenant, submitted.Request.Id, Manager, "tövsiyəm var");

        Assert.Equal(ShiftSwapOutcome.Ok, ok.Outcome);
        Assert.Equal("tövsiyəm var", ok.Request!.ManagerNote);
        // Store Manager TƏSDİQ ETMİR — status toxunulmaz qalır.
        Assert.Equal(SwapStatus.PendingApproval, ok.Request.Status);
    }

    [Fact]
    public async Task PendingInbox_Without_ApproveSwap_Flag_Throws()
    {
        var f = new Fixture(grantApprover: false);

        await Assert.ThrowsAsync<ShiftPermissionException>(() =>
            f.Swap.PendingInboxAsync(HrScope, Tenant, Approver));
    }

    [Fact]
    public async Task PendingInbox_Lists_Only_Undecided_Requests()
    {
        var f = new Fixture();
        var keep = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);
        var decide = await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target.AddDays(1), Reason);
        await f.Swap.ApproveAsync(HrScope, Tenant, decide.Request!.Id, Approver);

        var inbox = await f.Swap.PendingInboxAsync(HrScope, Tenant, Approver);

        Assert.Single(inbox);
        Assert.Equal(keep.Request!.Id, inbox[0].Id);
    }

    [Fact]
    public async Task MyRequests_Page_Size_Comes_From_Root_Limit()
    {
        var f = new Fixture();
        f.Limits.Set(SystemLimitKey.ShiftSwapHistoryPageSize, "1");
        await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target, Reason);
        await f.Swap.SubmitAsync(HrScope, Tenant, Emp, Target.AddDays(1), Reason);

        var history = await f.Swap.MyRequestsAsync(Tenant, Emp);

        Assert.Single(history);
        Assert.Equal(1, f.Swaps.LastLimit);
    }

    // ─────────────────────────── FIXTURE + FAKE-LƏR ─────────────────────────── //

    private sealed class Fixture
    {
        public Fixture(bool grantApprover = true)
        {
            if (grantApprover) Permissions.Grant(Approver, Permission.CanApproveShiftSwap);

            var planning = new ShiftPlanningUseCase(
                Shifts,
                new ShiftPlanningUseCaseTests.FakeLeaveRequestRepository(),
                Permissions, Audit,
                notifier: null, labor: null, documents: null,
                annualLeave: AnnualLeave, schedules: null);

            Swap = new ShiftSwapUseCase(
                Swaps, new ShiftPlanningUseCaseTests.FakeClock(T0), new NoopDispatcher(), Audit,
                Permissions, planning, Notifier, Limits, Toggles);
        }

        public FakeSwapRepository Swaps { get; } = new();
        public ShiftPlanningUseCaseTests.FakeShiftPlanningRepository Shifts { get; } = new();
        public ShiftPlanningUseCaseTests.FakePermissionService Permissions { get; } = new();
        public ShiftPlanningUseCaseTests.FakeAuditLog Audit { get; } = new();
        public ShiftPlanningUseCaseTests.FakeAnnualLeaveRepository AnnualLeave { get; } = new();
        public FakeSystemLimits Limits { get; } = new();
        public FakeToggles Toggles { get; } = new();
        public FakeSwapNotifier Notifier { get; } = new();
        public ShiftSwapUseCase Swap { get; }
    }

    private sealed class FakeSwapRepository : IShiftSwapRepository
    {
        private readonly Dictionary<(Guid, Guid), ShiftSwapRequest> _rows = new();

        public int LastLimit { get; private set; }

        public Task<ShiftSwapRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_rows.TryGetValue((t, id), out var r) ? r : null);

        public Task SaveAsync(ShiftSwapRequest r, CancellationToken ct = default)
        {
            _rows[(r.TenantId, r.Id)] = r;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ShiftSwapRequest>> ListPendingAsync(
            Guid tenantId, Guid? storeId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShiftSwapRequest>>(_rows.Values
                .Where(r => r.TenantId == tenantId && r.Status == SwapStatus.PendingApproval)
                .Where(r => storeId is null || r.StoreId == storeId)
                .OrderBy(r => r.CreatedAt).ToList());

        public Task<IReadOnlyList<ShiftSwapRequest>> ListForEmployeeAsync(
            Guid tenantId, Guid employeeId, int limit, CancellationToken ct = default)
        {
            LastLimit = limit;
            return Task.FromResult<IReadOnlyList<ShiftSwapRequest>>(_rows.Values
                .Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId)
                .OrderByDescending(r => r.CreatedAt).Take(limit).ToList());
        }

        public Task<ShiftSwapRequest?> FindOpenForDateAsync(
            Guid tenantId, Guid employeeId, DateOnly targetDate, CancellationToken ct = default) =>
            Task.FromResult(_rows.Values.FirstOrDefault(r =>
                r.TenantId == tenantId && r.EmployeeId == employeeId &&
                r.TargetDate == targetDate && r.Status == SwapStatus.PendingApproval));
    }

    private sealed class FakeSystemLimits : ISystemLimits
    {
        private readonly Dictionary<SystemLimitKey, string> _overrides = new();

        public void Set(SystemLimitKey key, string value) => _overrides[key] = value;

        private string Raw(SystemLimitKey key) =>
            _overrides.TryGetValue(key, out var v) ? v : DefaultLimits.Get(key) ?? "0";

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) => new(Raw(key));
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(int.TryParse(Raw(key), out var v) ? v : 0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(decimal.TryParse(Raw(key), out var v) ? v : 0m);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(Raw(key) is "1" or "true");
    }

    private sealed class FakeToggles : IFeatureModuleToggles
    {
        private readonly Dictionary<string, bool> _states = new();
        public void Set(string moduleKey, bool enabled) => _states[moduleKey] = enabled;
        public Task<bool> IsEnabledAsync(TenantScope scope, string moduleKey, CancellationToken ct = default) =>
            Task.FromResult(!_states.TryGetValue(moduleKey, out var enabled) || enabled);
    }

    private sealed class FakeSwapNotifier : IShiftSwapNotifier
    {
        public List<string> Sent { get; } = new();
        public Task NotifySwapPendingAsync(Guid t, DateOnly day, string reason, CancellationToken ct = default)
        {
            Sent.Add($"pending:{day:yyyy-MM-dd}");
            return Task.CompletedTask;
        }
        public Task NotifySwapDecidedAsync(Guid t, Guid emp, bool approved, DateOnly day,
            string? reason, bool isCritical, CancellationToken ct = default)
        {
            Sent.Add($"decided:{approved}:critical={isCritical}");
            return Task.CompletedTask;
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
