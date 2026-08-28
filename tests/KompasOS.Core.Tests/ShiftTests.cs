using System;
using KompasOS.Core.Domain.Shifts;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 3 — <see cref="ShiftAssignment"/> və <see cref="ShiftSwapRequest"/> invariantları.</summary>
public class ShiftTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Emp2 = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Mode = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Assigner = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Approver = new("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Manager = new("77777777-7777-7777-7777-777777777777");
    private static readonly DateOnly Day = new(2026, 3, 1);
    private static readonly DateTimeOffset T0 = new(2026, 2, 25, 8, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── ShiftAssignment ─────────────────────────── //

    [Fact]
    public void OffDay_With_WorkMode_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new ShiftAssignment(
            Guid.NewGuid(), Tenant, Emp, Day, isOffDay: true, workModeId: Mode));
    }

    [Fact]
    public void WorkingDay_Without_WorkMode_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new ShiftAssignment(
            Guid.NewGuid(), Tenant, Emp, Day, isOffDay: false, workModeId: null));
    }

    [Fact]
    public void WithMode_Returns_New_Immutable_Row()
    {
        var offDay = new ShiftAssignment(Guid.NewGuid(), Tenant, Emp, Day, isOffDay: true);
        var working = offDay.WithMode(Mode, Assigner, ShiftSource.ShiftSwap);
        Assert.NotSame(offDay, working);
        Assert.True(working.IsWorkingDay);
        Assert.Equal(Mode, working.WorkModeId);
        Assert.Equal(ShiftSource.ShiftSwap, working.Source);
        Assert.True(offDay.IsOffDay);   // orijinal dəyişmir
    }

    [Fact]
    public void AsOffDay_Strips_WorkMode()
    {
        var working = new ShiftAssignment(Guid.NewGuid(), Tenant, Emp, Day,
            isOffDay: false, workModeId: Mode);
        var off = working.AsOffDay(Assigner);
        Assert.True(off.IsOffDay);
        Assert.Null(off.WorkModeId);
    }

    // ─────────────────────────── ShiftSwapRequest ─────────────────────────── //

    [Fact]
    public void Short_Reason_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new ShiftSwapRequest(
            Guid.NewGuid(), Tenant, Emp, Day, reason: "abc", createdAt: T0));
    }

    [Fact]
    public void Fresh_Request_Is_PendingApproval_And_Emits_Event()
    {
        var req = Make();
        Assert.Equal(SwapStatus.PendingApproval, req.Status);
        Assert.IsType<ShiftSwapRequestedEvent>(Assert.Single(req.CollectEvents()));
    }

    [Fact]
    public void AttachManagerNote_Keeps_Status_Pending()
    {
        // Bölmə 3 struktur zəmanət: menecer sorğunu «yönləndirir», təsdiq etmir.
        var req = Make();
        req.AttachManagerNote(Manager, "menecer qeydi");
        Assert.Equal(SwapStatus.PendingApproval, req.Status);
        Assert.Equal(Manager, req.ManagerId);
    }

    [Fact]
    public void AttachManagerNote_After_Decision_Throws()
    {
        var req = Make();
        req.Approve(Approver, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => req.AttachManagerNote(Manager, "qeyd"));
    }

    [Fact]
    public void Employee_Cannot_Decide_Own_Request()
    {
        // Vəzifə ayrılığı.
        var req = Make();
        Assert.Throws<InvalidOperationException>(() => req.Approve(Emp, T0.AddHours(1)));
        Assert.Throws<InvalidOperationException>(() =>
            req.Reject(Emp, T0.AddHours(1), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void Reject_Requires_MinDecisionReason()
    {
        var req = Make();
        Assert.Throws<InvalidOperationException>(() =>
            req.Reject(Approver, T0.AddHours(1), "qısa"));
    }

    [Fact]
    public void Decision_Is_Terminal_Second_Call_Throws()
    {
        var req = Make();
        req.Approve(Approver, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => req.Approve(Approver, T0.AddHours(2)));
        Assert.Throws<InvalidOperationException>(() =>
            req.Reject(Approver, T0.AddHours(2), "yenidən rədd səbəbi"));
    }

    [Fact]
    public void Approve_Records_Decision_Event()
    {
        var req = Make();
        req.CollectEvents();   // yaradılış hadisəsini boşalt
        req.Approve(Approver, T0.AddHours(1));
        var evt = Assert.IsType<ShiftSwapDecidedEvent>(Assert.Single(req.CollectEvents()));
        Assert.True(evt.Approved);
        Assert.Equal(Approver, evt.ApproverId);
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static ShiftSwapRequest Make() =>
        new(Guid.NewGuid(), Tenant, Emp, Day, "səbəb yazıram burada", T0);
}
