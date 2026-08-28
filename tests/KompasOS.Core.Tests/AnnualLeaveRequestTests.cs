using System;
using KompasOS.Core.Domain.AnnualLeave;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 4 — <see cref="AnnualLeaveRequest"/> invariantları:
/// təsdiq/rədd, xəstəlik icazəsi (HR-5), CANCELLED-siz vəziyyət maşını (prefiks paterni), erkən qayıdış.</summary>
public class AnnualLeaveRequestTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Hr = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateOnly Start = new(2026, 4, 1);
    private static readonly DateOnly End = new(2026, 4, 10);
    private static readonly DateOnly Today = new(2026, 3, 20);
    private static readonly DateTimeOffset T0 = new(2026, 3, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EndDate_Before_StartDate_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new AnnualLeaveRequest(
            Guid.NewGuid(), Tenant, Emp, End, Start, T0));
    }

    [Fact]
    public void CalendarDays_Include_Both_Ends()
    {
        var r = Make();
        Assert.Equal(10, r.CalendarDays);   // 1..10 = 10 gün
    }

    [Fact]
    public void Employee_Cannot_Decide_Own_Request()
    {
        var r = Make();
        Assert.Throws<InvalidOperationException>(() => r.Approve(Emp, T0.AddHours(1), 8m));
        Assert.Throws<InvalidOperationException>(() =>
            r.Reject(Emp, T0.AddHours(1), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void Approve_Freezes_DeductedDays()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), deductedDays: 7.5m);
        Assert.Equal(AnnualLeaveStatus.Approved, r.Status);
        Assert.Equal(7.5m, r.DeductedDays);
    }

    [Fact]
    public void Approve_Negative_Days_Rejected()
    {
        var r = Make();
        Assert.Throws<InvalidOperationException>(() => r.Approve(Hr, T0.AddHours(1), -0.01m));
    }

    [Fact]
    public void Approve_Zero_Days_Is_Legal_For_OffDays()
    {
        // DB CHECK: `>= 0` (`> 0` DEYİL). Tam olaraq istirahət günlərinə düşən sorğu qanuni.
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), 0m);
        Assert.Equal(0m, r.DeductedDays);
    }

    // ─────────────────────────── XƏSTƏLİK İCAZƏSİ (HR-5) ─────────────────────────── //

    [Fact]
    public void ApproveAsSickLeave_Sets_Zero_Deducted_And_Prefixed_Note()
    {
        var r = Make();
        r.ApproveAsSickLeave(Hr, T0.AddHours(1), "B-2024/117");
        Assert.Equal(AnnualLeaveStatus.Approved, r.Status);
        Assert.Equal(0m, r.DeductedDays);
        Assert.True(r.IsSickLeave);
        Assert.False(r.IsCancelled);
        Assert.False(r.IsEarlyReturn);
    }

    [Fact]
    public void ApproveAsSickLeave_Rejects_Short_DocumentReference()
    {
        var r = Make();
        Assert.Throws<InvalidOperationException>(() =>
            r.ApproveAsSickLeave(Hr, T0.AddHours(1), "abc"));
    }

    // ─────────────────────────── LƏĞV (APPROVED → REJECTED, PREFİKS PATERNİ) ─────────────────────────── //

    [Fact]
    public void CancelApproved_Only_On_APPROVED_And_Before_StartDate()
    {
        var pending = Make();
        Assert.Throws<InvalidOperationException>(() =>
            pending.CancelApproved(Hr, T0.AddHours(1), "səbəb ən azı on simvol", Today));

        var startedToday = MakeStarting(Today);
        startedToday.Approve(Hr, T0.AddHours(1), 5m);
        Assert.Throws<InvalidOperationException>(() =>
            startedToday.CancelApproved(Hr, T0.AddHours(2), "səbəb ən azı on simvol", Today));
    }

    [Fact]
    public void CancelApproved_Returns_Frozen_Deducted_Days_And_Marks_Cancelled_Prefix()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), 7m);
        var restored = r.CancelApproved(Hr, T0.AddHours(2), "işçi vazkeçdi burada", Today);
        Assert.Equal(7m, restored);
        Assert.Equal(AnnualLeaveStatus.Rejected, r.Status);
        Assert.True(r.IsCancelled);
        Assert.False(r.IsEarlyReturn);
    }

    // ─────────────────────────── ERKƏN QAYIDIŞ ─────────────────────────── //

    [Fact]
    public void ReturnEarly_Before_Start_Points_To_CancelApproved()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), 7m);
        // returnDate < StartDate — bu tam ləğvdir, cancel_approved çağırılmalıdır.
        Assert.Throws<InvalidOperationException>(() =>
            r.ReturnEarly(Hr, T0.AddHours(2), "erkən qayıdış səbəbi",
                returnDate: Start.AddDays(-1), consumedDays: 0m));
    }

    [Fact]
    public void ReturnEarly_After_EndDate_Rejected()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), 7m);
        Assert.Throws<InvalidOperationException>(() =>
            r.ReturnEarly(Hr, T0.AddHours(2), "erkən qayıdış səbəbi",
                returnDate: End.AddDays(1), consumedDays: 5m));
    }

    [Fact]
    public void ReturnEarly_Shortens_EndDate_And_Keeps_APPROVED()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), 7m);
        // 5-ci gündən qayıdır → EndDate = returnDate - 1 = Start+3
        var returnDay = Start.AddDays(4);   // 5-ci gün
        var restored = r.ReturnEarly(Hr, T0.AddHours(2), "erkən qayıdış səbəbi",
            returnDate: returnDay, consumedDays: 4m);

        Assert.Equal(3m, restored);
        Assert.Equal(AnnualLeaveStatus.Approved, r.Status);   // status APPROVED QALIR
        Assert.Equal(Start.AddDays(3), r.EndDate);
        Assert.Equal(4m, r.DeductedDays);
        Assert.True(r.IsEarlyReturn);
        Assert.False(r.IsCancelled);
    }

    [Fact]
    public void ReturnEarly_Consumed_Greater_Than_Frozen_Blocked()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1), 3m);
        Assert.Throws<InvalidOperationException>(() =>
            r.ReturnEarly(Hr, T0.AddHours(2), "erkən qayıdış səbəbi",
                returnDate: Start.AddDays(4), consumedDays: 4m));
    }

    // ─────────────────────────── HADİSƏ ─────────────────────────── //

    [Fact]
    public void Fresh_Request_Emits_Requested_Event()
    {
        var r = Make();
        var evt = Assert.IsType<AnnualLeaveRequestedEvent>(Assert.Single(r.CollectEvents()));
        Assert.Equal(Emp, evt.EmployeeId);
        Assert.Equal(Start, evt.StartDate);
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static AnnualLeaveRequest Make() =>
        new(Guid.NewGuid(), Tenant, Emp, Start, End, T0);

    private static AnnualLeaveRequest MakeStarting(DateOnly startingToday) =>
        new(Guid.NewGuid(), Tenant, Emp, startingToday, startingToday.AddDays(5), T0);
}
