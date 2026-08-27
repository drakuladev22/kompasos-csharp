namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// SPEC Faza 3 — vəziyyət-keçidi qaydalarının yeganə mənbəyi.
/// Bütün keçidlər burada mərkəzləşdirilib; use-case-lər <see cref="TryTransition"/>-a müraciət edir.
/// </summary>
public static class WorkerStateMachine
{
    /// <summary>
    /// Verilmiş cari vəziyyət + hadisə üçün növbəti vəziyyəti hesablayır.
    /// SPEC-də müəyyən keçidlər (məs. `OnDuty → CheckingIn`) qadağandır.
    /// </summary>
    public static bool TryTransition(WorkerState current, WorkerEvent evt, out WorkerState next)
    {
        next = current;
        switch (current)
        {
            case WorkerState.Available:
                if (evt == WorkerEvent.CheckInStarted) { next = WorkerState.CheckingIn; return true; }
                if (evt == WorkerEvent.Locked) { next = WorkerState.Unavailable; return true; }
                break;
            case WorkerState.CheckingIn:
                if (evt == WorkerEvent.CheckInVerified) { next = WorkerState.OnDuty; return true; }
                if (evt == WorkerEvent.CheckInRejected) { next = WorkerState.Available; return true; }
                if (evt == WorkerEvent.CheckInTimeout) { next = WorkerState.Available; return true; }
                if (evt == WorkerEvent.Locked) { next = WorkerState.Unavailable; return true; }
                break;
            case WorkerState.OnDuty:
                if (evt == WorkerEvent.LeaveApproved) { next = WorkerState.OnLeave; return true; }
                if (evt == WorkerEvent.ShiftEnded) { next = WorkerState.Available; return true; }
                if (evt == WorkerEvent.Locked) { next = WorkerState.Unavailable; return true; }
                break;
            case WorkerState.OnLeave:
                if (evt == WorkerEvent.ReturnConfirmed) { next = WorkerState.OnDuty; return true; }
                if (evt == WorkerEvent.ShiftEnded) { next = WorkerState.Available; return true; }
                break;
            case WorkerState.Unavailable:
                if (evt == WorkerEvent.Unlocked) { next = WorkerState.Available; return true; }
                break;
        }
        return false;
    }
}

public enum WorkerEvent
{
    CheckInStarted,
    CheckInVerified,
    CheckInRejected,
    CheckInTimeout,
    LeaveApproved,
    ReturnConfirmed,
    ShiftEnded,
    Locked,
    Unlocked
}
