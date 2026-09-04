#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;
using TaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 6 — <see cref="TaskWorkflowUseCase"/> invariantları:
/// yalnız assignee sübut göndərə bilər, self-review qadağası, planlayıcı BİR DƏFƏ eskalasiya edir.
/// <para>
/// Bu fayl AXIN məntiqini yoxlayır, səlahiyyət qapısını yox — ona görə aktor həmişə
/// səlahiyyətlidir (<see cref="AlwaysAllowPermissions"/>). Qapının özü
/// <c>TaskAssignmentPermissionTests</c>-dədir; naxış <c>AttendanceApprovalUseCase</c>
/// testlərindəki K-20 ayrımının eynisidir.
/// </para>
/// </summary>
public class TaskWorkflowUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Assignee = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Manager = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Reviewer = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Outsider = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Store = new("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = new(2026, 3, 5, 9, 0, 0, TimeSpan.Zero);

    /// <summary>HR/CEO kəsimi — <c>storeId</c> optional olan yeganə hal.</summary>
    private static StoreScope Scope => StoreScope.AllStores(TenantScope.ForTests(Tenant));

    // ─────────────────────────── ASSIGN ─────────────────────────── //

    [Fact]
    public async Task Assign_Creates_Task_In_Open_Status()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var r = await uc.AssignAsync(Scope, Tenant, "başlıq nümunə", Assignee, Manager, Deadline);
        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskStatus.Open, r.Task!.Status);
    }

    [Fact]
    public async Task Assign_Invalid_Deadline_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.AssignAsync(Scope, Tenant, "başlıq", Assignee, Manager, deadline: T0);
        Assert.Equal(TaskWorkflowOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task SelfCorrection_Uses_EmployeeSelfCorrection_Source()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.RequestSelfCorrectionAsync(Scope, Tenant, "öz düzəlişim", Assignee, Deadline, storeId: Store);
        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskSource.EmployeeSelfCorrection, r.Task!.Source);
        Assert.Equal(Assignee, r.Task.AssignedBy);   // özü
    }

    // ─────────────────────────── SUBMIT EVIDENCE ─────────────────────────── //

    [Fact]
    public async Task Submit_Wrong_Assignee_Unauthorized()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var assigned = await uc.AssignAsync(Scope, Tenant, "başlıq nümunə", Assignee, Manager, Deadline);

        var r = await uc.SubmitEvidenceAsync(Scope, Tenant, assigned.Task!.Id, Outsider, new[] { "url" });
        Assert.Equal(TaskWorkflowOutcome.Unauthorized, r.Outcome);
    }

    [Fact]
    public async Task Submit_Moves_Task_To_EvidenceSubmitted()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var assigned = await uc.AssignAsync(Scope, Tenant, "başlıq nümunə", Assignee, Manager, Deadline);

        var r = await uc.SubmitEvidenceAsync(Scope, Tenant, assigned.Task!.Id, Assignee, new[] { "http://ev/1" });
        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskStatus.EvidenceSubmitted, r.Task!.Status);
    }

    // ─────────────────────────── APPROVE / REJECT ─────────────────────────── //

    [Fact]
    public async Task Approve_SelfReview_Blocked_For_SelfCorrection()
    {
        // Self-correction case-də assignee=assignedBy; approve edən özü olsa qadağa işə düşür.
        var repo = new Repo();
        var uc = MakeUc(repo);
        var made = await uc.RequestSelfCorrectionAsync(Scope, Tenant, "öz düzəlişim", Assignee, Deadline, storeId: Store);
        await uc.SubmitEvidenceAsync(Scope, Tenant, made.Task!.Id, Assignee, new[] { "http://ev/1" });

        var r = await uc.ApproveEvidenceAsync(Scope, Tenant, made.Task.Id, Assignee);
        Assert.Equal(TaskWorkflowOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Approve_Moves_To_Approved()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var assigned = await uc.AssignAsync(Scope, Tenant, "başlıq nümunə", Assignee, Manager, Deadline);
        await uc.SubmitEvidenceAsync(Scope, Tenant, assigned.Task!.Id, Assignee, new[] { "http://ev/1" });

        var r = await uc.ApproveEvidenceAsync(Scope, Tenant, assigned.Task.Id, Reviewer);
        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskStatus.Approved, r.Task!.Status);
    }

    [Fact]
    public async Task Reject_Requires_Reason_And_Reopens_Review_Loop()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var assigned = await uc.AssignAsync(Scope, Tenant, "başlıq nümunə", Assignee, Manager, Deadline);
        await uc.SubmitEvidenceAsync(Scope, Tenant, assigned.Task!.Id, Assignee, new[] { "http://ev/1" });

        var shortReason = await uc.RejectEvidenceAsync(Scope, Tenant, assigned.Task.Id, Reviewer, "qısa");
        Assert.Equal(TaskWorkflowOutcome.InvalidState, shortReason.Outcome);

        var ok = await uc.RejectEvidenceAsync(Scope, Tenant, assigned.Task.Id, Reviewer, "sənəd düzgün deyil bunu bax");
        Assert.Equal(TaskWorkflowOutcome.Ok, ok.Outcome);
        Assert.Equal(TaskStatus.Rejected, ok.Task!.Status);
    }

    // ─────────────────────────── ESKALASİYA ─────────────────────────── //

    [Fact]
    public async Task RunEscalationCycle_Only_Once_Per_Task()
    {
        // Planlayıcı iki dövrə çağırsa da eyni tapşırıq üçün yalnız bir dəfə eskalasiya olur.
        var repo = new Repo();
        var task = new TaskEntity(Guid.NewGuid(), Tenant, "gecikmiş tapşırıq",
            Assignee, Manager, Deadline, T0);
        repo.All[task.Id] = task;

        var uc = MakeUc(repo, now: Deadline.AddMinutes(30));
        var first = await uc.RunEscalationCycleAsync(Tenant);
        var second = await uc.RunEscalationCycleAsync(Tenant);
        Assert.Equal(1, first);
        Assert.Equal(0, second);
        Assert.Equal(TaskStatus.Overdue, repo.All[task.Id].Status);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static TaskWorkflowUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified, DateTimeOffset? now = null)
    {
        return new TaskWorkflowUseCase(repo,
            new StaticClock(now ?? T0, trust), new NoopDispatcher(), new NoopAudit(),
            AlwaysAllowPermissions.Instance, new StoreStaffDirectory());
    }

    private sealed class Repo : ITaskRepository
    {
        public ConcurrentDictionary<Guid, TaskEntity> All { get; } = new();
        public Task<TaskEntity?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var task) ? task : null);
        public Task<IReadOnlyList<TaskEntity>> ListOverdueUnescalatedAsync(Guid t, DateTimeOffset now, CancellationToken ct = default)
        {
            var list = new List<TaskEntity>();
            foreach (var task in All.Values)
                if (task.NeedsEscalation(now)) list.Add(task);
            return Task.FromResult<IReadOnlyList<TaskEntity>>(list);
        }
        public Task SaveAsync(TaskEntity task, CancellationToken ct = default) { All[task.Id] = task; return Task.CompletedTask; }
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
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
