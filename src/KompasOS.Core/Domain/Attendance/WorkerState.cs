using System;

namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// SPEC Faza 3 — İşçi Ana Ekranının 5-vəziyyət dövrəsi.
/// </summary>
public enum WorkerState
{
    /// <summary>Başlanğıc — işçi işə çıxmaq üçün hazırdır.</summary>
    Available = 0,

    /// <summary>Morning Check-in prosesindədir (STEP A/B/C).</summary>
    CheckingIn = 1,

    /// <summary>Şift aktivdir — 🟢 Mağazada.</summary>
    OnDuty = 2,

    /// <summary>İcazədə — STEP1/2 nəticəsində.</summary>
    OnLeave = 3,

    /// <summary>Kilidli / problem — PIN lockout, üz kilid, sistem xətası.</summary>
    Unavailable = 4
}

/// <summary>
/// SPEC-in `attendance_records` cədvəlindəki server-vaxtı ilə "etibar səviyyəsi" sütunu.
/// </summary>
public enum TimeTrustLevel
{
    Untrusted = 0,
    MonotonicEstimate = 1,
    ServerVerified = 2
}
