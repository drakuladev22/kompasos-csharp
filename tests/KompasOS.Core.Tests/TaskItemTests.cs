using System;
using KompasOS.Core.Domain.Tasks;
using Xunit;
using TaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 6 — <see cref="TaskItem"/> vəziyyət maşını invariantları:
/// sübut yükləmə, təsdiq/rədd, ləğv, eskalasiya, self-review qadağası (self-correction istisnası daxil).</summary>
public class TaskItemTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Assignee = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Manager = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Reviewer = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = new(2026, 3, 5, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── YARADILIŞ ─────────────────────────── //

    [Fact]
    public void Deadline_Must_Be_After_Creation()
    {
        Assert.Throws<InvalidOperationException>(() => new TaskItem(
            Guid.NewGuid(), Tenant, "başlıq", Assignee, Manager, T0, T0));
        Assert.Throws<InvalidOperationException>(() => new TaskItem(
            Guid.NewGuid(), Tenant, "başlıq", Assignee, Manager, T0.AddMinutes(-1), T0));
    }

    [Fact]
    public void Short_Or_Long_Title_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new TaskItem(
            Guid.NewGuid(), Tenant, "ab", Assignee, Manager, Deadline, T0));
        Assert.Throws<InvalidOperationException>(() => new TaskItem(
            Guid.NewGuid(), Tenant, new string('x', TaskItem.MaxTitleLength + 1),
            Assignee, Manager, Deadline, T0));
    }

    // ─────────────────────────── SÜBUT YÜKLƏMƏ ─────────────────────────── //

    [Fact]
    public void SubmitEvidence_Requires_Non_Empty_When_Required()
    {
        var t = Make();
        Assert.Throws<InvalidOperationException>(() => t.SubmitEvidence(new[] { "", "  " }, T0.AddHours(1)));
    }

    [Fact]
    public void SubmitEvidence_Optional_Allows_Empty_When_Not_Required()
    {
        var t = Make(requiresEvidence: false);
        t.SubmitEvidence(new string[0], T0.AddHours(1));
        Assert.Equal(TaskStatus.EvidenceSubmitted, t.Status);
        Assert.Empty(t.EvidenceUrls);
    }

    [Fact]
    public void SubmitEvidence_From_Rejected_Reopens_Review_Loop()
    {
        // Bölmə 6: rədd edilmiş tapşırıq üçün yenidən sübut göndərilə bilər — «iş qalıb» siqnalı.
        var t = Submitted();
        t.Reject(Reviewer, T0.AddHours(2), "sənəd düzgün deyil bunu bax");
        Assert.Equal(TaskStatus.Rejected, t.Status);

        t.SubmitEvidence(new[] { "http://ev/2" }, T0.AddHours(3));
        Assert.Equal(TaskStatus.EvidenceSubmitted, t.Status);
        Assert.Null(t.RejectionReason);   // köhnə səbəb ekranda qalmasın
    }

    [Fact]
    public void SubmitEvidence_From_Terminal_Rejected()
    {
        var t = Submitted();
        t.Approve(Reviewer, T0.AddHours(2));
        Assert.Throws<InvalidOperationException>(() =>
            t.SubmitEvidence(new[] { "http://ev/1" }, T0.AddHours(3)));
    }

    // ─────────────────────────── APPROVE / REJECT ─────────────────────────── //

    [Fact]
    public void Approve_Only_When_EvidenceSubmitted()
    {
        var t = Make();
        Assert.Throws<InvalidOperationException>(() => t.Approve(Reviewer, T0.AddHours(2)));
    }

    [Fact]
    public void SelfCorrection_Self_Review_Blocked()
    {
        // v2 Faza 4.2 açıq tələb: işçi öz uyğunsuzluğunu özü həll edə bilməz.
        var t = new TaskItem(
            Guid.NewGuid(), Tenant, "self correction başlıq",
            assigneeId: Assignee, assignedBy: Assignee, Deadline, T0,
            source: TaskSource.EmployeeSelfCorrection);
        t.SubmitEvidence(new[] { "http://ev/1" }, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => t.Approve(Assignee, T0.AddHours(2)));
    }

    [Fact]
    public void Reject_Requires_MinReason()
    {
        var t = Submitted();
        Assert.Throws<InvalidOperationException>(() => t.Reject(Reviewer, T0.AddHours(2), "qısa"));
    }

    [Fact]
    public void Approve_Terminal_Second_Attempt_Rejected()
    {
        var t = Submitted();
        t.Approve(Reviewer, T0.AddHours(2));
        Assert.Throws<InvalidOperationException>(() => t.Approve(Reviewer, T0.AddHours(3)));
    }

    // ─────────────────────────── CANCEL ─────────────────────────── //

    [Fact]
    public void Cancel_Blocked_On_Terminal_State()
    {
        var t = Submitted();
        t.Approve(Reviewer, T0.AddHours(2));
        Assert.Throws<InvalidOperationException>(() => t.Cancel(Manager, T0.AddHours(3)));
    }

    [Fact]
    public void Cancel_Moves_To_Cancelled_State()
    {
        var t = Make();
        t.Cancel(Manager, T0.AddHours(1));
        Assert.Equal(TaskStatus.Cancelled, t.Status);
        Assert.True(t.Status.IsTerminal());
    }

    // ─────────────────────────── ESKALASİYA ─────────────────────────── //

    [Fact]
    public void IsOverdue_Only_When_Outstanding_And_Past_Deadline()
    {
        var t = Make();
        Assert.False(t.IsOverdue(T0.AddHours(1)));
        Assert.True(t.IsOverdue(Deadline.AddSeconds(1)));

        var terminal = Submitted();
        terminal.Approve(Reviewer, T0.AddHours(1));
        Assert.False(terminal.IsOverdue(Deadline.AddDays(1)));
    }

    [Fact]
    public void Escalate_Runs_Once_And_Sets_Overdue_Only_When_Assignee_Blamed()
    {
        var t = Make();
        t.CollectEvents();
        t.Escalate(Deadline.AddMinutes(30));
        Assert.Equal(Deadline.AddMinutes(30), t.EscalatedAt);
        Assert.Equal(TaskStatus.Overdue, t.Status);
        var evt = Assert.IsType<TaskDeadlineEscalatedEvent>(Assert.Single(t.CollectEvents()));
        Assert.Equal(30, evt.OverdueMinutes);

        // İkinci Escalate — heç nə etmir, hadisə yaymır.
        t.Escalate(Deadline.AddMinutes(60));
        Assert.Empty(t.CollectEvents());
    }

    [Fact]
    public void Escalate_Does_Not_Move_EvidenceSubmitted_To_Overdue()
    {
        // Bölmə 6: təsdiq gözləyəndə günah təsdiqləyəndədir, icraçıda deyil.
        var t = Submitted();
        t.CollectEvents();
        t.Escalate(Deadline.AddMinutes(30));
        // Status EvidenceSubmitted qalır, EscalatedAt təyin olunur.
        Assert.Equal(TaskStatus.EvidenceSubmitted, t.Status);
        Assert.Equal(Deadline.AddMinutes(30), t.EscalatedAt);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static TaskItem Make(bool requiresEvidence = true) =>
        new(Guid.NewGuid(), Tenant, "başlıq nümunə", Assignee, Manager,
            Deadline, T0, requiresEvidence: requiresEvidence);

    private static TaskItem Submitted()
    {
        var t = Make();
        t.SubmitEvidence(new[] { "http://ev/1" }, T0.AddHours(1));
        return t;
    }
}
