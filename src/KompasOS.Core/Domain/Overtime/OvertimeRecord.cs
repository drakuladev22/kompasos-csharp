using System;

namespace KompasOS.Core.Domain.Overtime;

public enum OvertimeSource
{
    AutoAttendance = 0,
    ManualAdjustment = 1,
}

/// <summary>
/// SPEC v2 kompasos11.md Faza 6 — norma üstü iş sətri (Python <c>overtime_tracking.py</c> köçürməsi).
/// <para>
/// <b>Bir işçi-gün üçün TƏK sətir (DB UNIQUE):</b> həftəlik norma ayrıca sətirdə yox, gündəlik
/// sətirlərə paylanır — əks halda eyni saat iki sətirdə görünüb hesabatda İKİQAT sayılardı.
/// </para>
/// <para>
/// <b>Frozen record:</b> tabel təsdiqindən sonra sətir immutable-dir; audit izini pozmasın deyə
/// yenidən hesablama YENİ sətir ilə upsert edir.
/// </para>
/// </summary>
public sealed record OvertimeRecord(
    Guid TenantId,
    Guid EmployeeId,
    DateOnly WorkDate,
    decimal NormHours,
    decimal ActualHours,
    decimal HoursOverNorm,
    OvertimeSource Source)
{
    public bool HasOvertime => HoursOverNorm > 0m;
}

/// <summary>Bir işçinin bir gününə aid ölçülə bilən iş dövrü — provider `spans_for`
/// buradan zəncirlənir.</summary>
public sealed record WorkedSpan(
    Guid EmployeeId, DateOnly WorkDate,
    decimal WorkedHours, bool IsMeasurable);
