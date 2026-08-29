using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Compliance;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 6 #14 — Əmək qanunu XƏBƏRDARLIQ məsləhətçisi. Python <c>labor_compliance.py</c>
/// köçürməsi. <b>YAZMIR:</b> nə repository-yə, nə audit-ə toxunur — xəbərdarlıq təyinatın
/// nəticəsi deyil, onun HAQQINDA fikirdir; ayrıca saxlansa "xəbərdarlıq var, təyinat geri
/// qaytarılıb" uyğunsuzluğu yaranardı.
/// <para>Pəncərə <see cref="LaborLimits.MaxConsecutiveWorkDays"/>-dən <b>geniş</b> olmalıdır
/// (bax modul başlığı): sayğac yalnız pəncərədəki günləri saya bilir. Buradakı radius
/// hədd + 1 gündür.</para>
/// </summary>
public sealed class LaborComplianceUseCase
{
    private const int WindowMarginDays = 1;

    private readonly ILaborShiftReader _shifts;
    private readonly ILaborLimitsProvider _limitsProvider;

    public LaborComplianceUseCase(ILaborShiftReader shifts, ILaborLimitsProvider limitsProvider)
    {
        _shifts = shifts;
        _limitsProvider = limitsProvider;
    }

    public async Task<IReadOnlyList<LaborRuleFinding>> ReviewAsync(
        Guid tenantId, Guid employeeId, DateOnly shiftDate, bool isOffDay,
        ShiftSchedule? schedule, CancellationToken ct = default)
    {
        var limits = await _limitsProvider.LoadAsync(tenantId, ct).ConfigureAwait(false);
        var radius = Math.Max(limits.MaxConsecutiveWorkDays, 1) + WindowMarginDays;
        var start = shiftDate.AddDays(-radius);
        var end = shiftDate.AddDays(radius);
        var stored = await _shifts.ListRangeAsync(TenantScope.Create(tenantId), employeeId, start, end, ct).ConfigureAwait(false);

        var window = new List<PlannedShift>();
        foreach (var s in stored)
            if (s.EmployeeId == employeeId)   // sahtə/keş süzgəci pozarsa özümüz süzürük
                window.Add(new PlannedShift(s.ShiftDate, s.IsOffDay, s.Schedule));

        var target = new PlannedShift(shiftDate, isOffDay, schedule);
        return LaborRuleEvaluator.Evaluate(target, window, limits);
    }
}

/// <summary>Pəncərədəki mövcud təyinatların oxu portu.</summary>
public interface ILaborShiftReader
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<StoredShift>> ListRangeAsync(
        Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu pəncərə oxusu — bağlantı GUC + WHERE NULL-OR-match.</summary>
    Task<IReadOnlyList<StoredShift>> ListRangeAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListRangeAsync(tid, employeeId, start, end, ct);
#pragma warning restore CS0618
    }
}

public sealed record StoredShift(Guid EmployeeId, DateOnly ShiftDate, bool IsOffDay, ShiftSchedule? Schedule);

/// <summary>ROOT parametrlərinin oxu portu — dörd əmək qanunu limitini qaytarır.</summary>
public interface ILaborLimitsProvider
{
    Task<LaborLimits> LoadAsync(Guid tenantId, CancellationToken ct = default);
}
