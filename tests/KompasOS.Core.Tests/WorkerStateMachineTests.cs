using KompasOS.Core.Domain.Attendance;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — 5-vəziyyət dövrəsinin transition qaydaları.</summary>
public class WorkerStateMachineTests
{
    [Theory]
    [InlineData(WorkerState.Available, WorkerEvent.CheckInStarted, WorkerState.CheckingIn, true)]
    [InlineData(WorkerState.Available, WorkerEvent.Locked, WorkerState.Unavailable, true)]
    [InlineData(WorkerState.Available, WorkerEvent.ShiftEnded, WorkerState.Available, false)]

    [InlineData(WorkerState.CheckingIn, WorkerEvent.CheckInVerified, WorkerState.OnDuty, true)]
    [InlineData(WorkerState.CheckingIn, WorkerEvent.CheckInRejected, WorkerState.Available, true)]
    [InlineData(WorkerState.CheckingIn, WorkerEvent.CheckInTimeout, WorkerState.Available, true)]
    [InlineData(WorkerState.CheckingIn, WorkerEvent.LeaveApproved, WorkerState.CheckingIn, false)]

    [InlineData(WorkerState.OnDuty, WorkerEvent.LeaveApproved, WorkerState.OnLeave, true)]
    [InlineData(WorkerState.OnDuty, WorkerEvent.ShiftEnded, WorkerState.Available, true)]
    [InlineData(WorkerState.OnDuty, WorkerEvent.CheckInStarted, WorkerState.OnDuty, false)]

    [InlineData(WorkerState.OnLeave, WorkerEvent.ReturnConfirmed, WorkerState.OnDuty, true)]
    [InlineData(WorkerState.OnLeave, WorkerEvent.ShiftEnded, WorkerState.Available, true)]
    [InlineData(WorkerState.OnLeave, WorkerEvent.Locked, WorkerState.OnLeave, false)]  // OnLeave-də Locked keçidi yoxdur

    [InlineData(WorkerState.Unavailable, WorkerEvent.Unlocked, WorkerState.Available, true)]
    [InlineData(WorkerState.Unavailable, WorkerEvent.CheckInStarted, WorkerState.Unavailable, false)]
    public void Transition_Rules(WorkerState from, WorkerEvent evt, WorkerState expectedNext, bool expectedOk)
    {
        var ok = WorkerStateMachine.TryTransition(from, evt, out var next);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedNext, next);
    }
}
