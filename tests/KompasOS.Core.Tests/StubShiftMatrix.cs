using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Shifts;

namespace KompasOS.Core.Tests;

/// <summary>
/// İllik məzuniyyət hesablamaları üçün minimal Shift Matrix qoşması.
///
/// <para>
/// <b>Niyə lazım oldu:</b> <c>WORKING_DAYS</c> rejimində istirahət günləri artıq
/// şənbə/bazar DEYİL — SPEC-in tələb etdiyi kimi işçinin Shift Matrix sətirlərindən gəlir.
/// Testlərin isə konkret istirahət günü dəstinə ehtiyacı var.
/// </para>
/// <para>
/// <b>Defolt davranış — həftəsonu istirahətdir:</b> matrisi açıq verməyən köhnə testlər
/// eyni rəqəmi almalıdır, əks halda dəyişiklik onların NƏYİ yoxladığını da dəyişərdi.
/// Bu, məhsul kodunda QADAĞAN olan fərziyyədir (orada matris məcburidir) — burada isə
/// sadəcə test məlumatıdır və <see cref="OffDays"/> ilə istənilən vaxt əvəzlənir.
/// </para>
/// </summary>
internal sealed class StubShiftMatrix : IShiftPlanningRepository
{
    /// <summary>
    /// İstirahət günləri. <c>null</c> = «həftəsonu istirahətdir» defoltu (yuxarıdakı şərh).
    /// </summary>
    public IReadOnlySet<DateOnly>? OffDays { get; set; }

    /// <summary>Yalnız verilmiş günləri istirahət sayır — həftəsonu defoltu söndürülür.</summary>
    public StubShiftMatrix WithOffDays(params DateOnly[] days)
    {
        OffDays = new HashSet<DateOnly>(days);
        return this;
    }

    private static readonly Guid WorkMode = new("99999999-9999-9999-9999-999999999999");

    public Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
        TenantScope tenantScope, DateOnly start, DateOnly end,
        IReadOnlyCollection<Guid>? storeIds = null,
        IReadOnlyCollection<Guid>? employeeIds = null,
        bool includeStorelessEmployees = false,
        CancellationToken ct = default)
    {
        var employeeId = employeeIds?.FirstOrDefault() ?? Guid.Empty;
        var rows = new List<ShiftAssignment>();

        for (var d = start; d <= end; d = d.AddDays(1))
        {
            var off = OffDays is not null
                ? OffDays.Contains(d)
                : d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

            rows.Add(new ShiftAssignment(
                Guid.NewGuid(), tenantScope.TenantId, employeeId, d,
                isOffDay: off, workModeId: off ? null : WorkMode));
        }

        return Task.FromResult<IReadOnlyList<ShiftAssignment>>(rows);
    }

    // ─── İstifadə olunmayan üzvlər — fail-loud ───────────────────────────────
    private static T Unsupported<T>([System.Runtime.CompilerServices.CallerMemberName] string? member = null) =>
        throw new NotSupportedException($"{member} bu qoşmada dəstəklənmir.");

    public Task<ShiftAssignment?> GetAssignmentAsync(TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default) => Unsupported<Task<ShiftAssignment?>>();
    public Task SaveAssignmentAsync(TenantScope tenantScope, ShiftAssignment assignment, CancellationToken ct = default) => Unsupported<Task>();
    public Task ClearAssignmentAsync(TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default) => Unsupported<Task>();
}

/// <summary>Shift Matrix oxunmayan hal — istisna UDULMAMALIDIR.</summary>
internal sealed class ThrowingShiftMatrix : IShiftPlanningRepository
{
    public Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
        TenantScope tenantScope, DateOnly start, DateOnly end,
        IReadOnlyCollection<Guid>? storeIds = null,
        IReadOnlyCollection<Guid>? employeeIds = null,
        bool includeStorelessEmployees = false,
        CancellationToken ct = default)
        => throw new InvalidOperationException("Shift Matrix əlçatmazdır.");

    public Task<ShiftAssignment?> GetAssignmentAsync(TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default)
        => throw new NotSupportedException();
    public Task SaveAssignmentAsync(TenantScope tenantScope, ShiftAssignment assignment, CancellationToken ct = default)
        => throw new NotSupportedException();
    public Task ClearAssignmentAsync(TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default)
        => throw new NotSupportedException();
}
