using System;

namespace KompasOS.Core.Domain.Shifts;

/// <summary>
/// SPEC bölmə 3 — <c>shift_assignments.source</c>: dəyişikliyin MƏNBƏYİ.
/// <para>
/// Audit sualı «bu günü kim dəyişdi» → <c>AssignedBy</c>; «niyə dəyişdi» → bu enum.
/// </para>
/// </summary>
public enum ShiftSource
{
    /// <summary>Admin planlaması (Interactive Shift Matrix).</summary>
    AdminMatrix = 0,
    /// <summary>İşçinin təsdiqlənmiş sorğusu (SHIFT_SWAP).</summary>
    ShiftSwap = 1,
}

/// <summary>
/// SPEC bölmə 3 — Bir işçinin bir günü (<c>shift_assignments</c> sətri).
/// <para>
/// <b>DƏYİŞMƏZ:</b> təqvim hüceyrəsi dəyişdirilmir, YENİSİ yazılır. «Köhnə/yeni dəyər»
/// cütünü audit üçün əldə saxlamaq üçün. <see cref="WithMode"/> və <see cref="AsOffDay"/>
/// yeni sətir qaytarır.
/// </para>
/// <para>
/// <b>DB <c>chk_shift_mode</c> təkrarlanır (defense-in-depth):</b> istirahət günündə iş
/// rejimi ola bilməz; iş günündə isə MƏCBURİDİR.
/// </para>
/// </summary>
public sealed record ShiftAssignment
{
    public ShiftAssignment(
        Guid assignmentId, Guid tenantId, Guid employeeId, DateOnly shiftDate,
        bool isOffDay = false, Guid? workModeId = null,
        Guid? assignedBy = null, ShiftSource source = ShiftSource.AdminMatrix)
    {
        if (isOffDay && workModeId is not null)
            throw new InvalidOperationException(
                "İstirahət gününə iş rejimi təyin edilə bilməz.");
        if (!isOffDay && workModeId is null)
            throw new InvalidOperationException(
                "İş günü üçün iş rejimi MƏCBURİDİR — onsuz gecikmə hesablana bilməz.");

        AssignmentId = assignmentId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        ShiftDate = shiftDate;
        IsOffDay = isOffDay;
        WorkModeId = workModeId;
        AssignedBy = assignedBy;
        Source = source;
    }

    public Guid AssignmentId { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public DateOnly ShiftDate { get; }
    public bool IsOffDay { get; }
    public Guid? WorkModeId { get; }
    public Guid? AssignedBy { get; }
    public ShiftSource Source { get; }

    public bool IsWorkingDay => !IsOffDay;

    /// <summary>İş günü kimi yenidən təyin edir — YENİ sətir qaytarır.</summary>
    public ShiftAssignment WithMode(Guid workModeId, Guid assignedBy,
        ShiftSource source = ShiftSource.AdminMatrix) =>
        new(AssignmentId, TenantId, EmployeeId, ShiftDate,
            isOffDay: false, workModeId: workModeId, assignedBy: assignedBy, source: source);

    /// <summary>İstirahət gününə çevirir (iş rejimi avtomatik silinir).</summary>
    public ShiftAssignment AsOffDay(Guid assignedBy,
        ShiftSource source = ShiftSource.AdminMatrix) =>
        new(AssignmentId, TenantId, EmployeeId, ShiftDate,
            isOffDay: true, workModeId: null, assignedBy: assignedBy, source: source);
}
