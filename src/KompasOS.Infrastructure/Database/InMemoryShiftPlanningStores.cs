using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Database;

// Bu fayl SPEC bölmə 3 (Interactive Shift Matrix + Növbə Dəyişmə Sorğusu) portlarının
// **in-memory fallback** impl-lərini saxlayır. Səbəb InMemoryWave3Stores.cs-dəki ilə eynidir:
// WPF/DI konteyneri DSN olmadan da (bootstrap, onboard flow) boot etsin deyə hər portun bir
// default implementasiyası olmalıdır. Real Postgres impl-ləri data-sync-agent tərəfindən
// eyni interfeyslərə qarşı yazılır.
// Bütün siniflər kilid/ConcurrentDictionary ilə thread-safe-dir — JobRunner və UI eyni
// instansiyanı paylaşa bilər.

// ─────────────────────────── SHIFT MATRIX ─────────────────────────── //

/// <summary>
/// <c>shift_assignments</c>-in in-memory ekvivalenti.
/// <para>
/// <b>Mağaza süzgəci işçi→mağaza xəritəsindən gəlir:</b> <see cref="ShiftAssignment"/> özü
/// <c>StoreId</c> DAŞIMIR (təyinat işçiyə bağlıdır, mağazaya yox — işçi transfer olsa köhnə
/// sətirlərdəki dondurulmuş mağaza həqiqətdən qopardı). Real SQL impl-i eyni səbəbdən
/// <c>employees</c> ilə JOIN edir; burada <see cref="SeedEmployeeStore"/> həmin JOIN-i əvəz edir.
/// </para>
/// </summary>
public sealed class InMemoryShiftPlanningRepository : IShiftPlanningRepository
{
    private readonly Dictionary<(Guid Tenant, Guid Employee, DateOnly Day), ShiftAssignment> _rows = new();
    private readonly ConcurrentDictionary<Guid, Guid> _employeeStores = new();
    private readonly object _gate = new();

    /// <summary>İşçinin mağazasını qeyd edir — <c>ListRangeAsync</c> mağaza süzgəci üçün.</summary>
    public void SeedEmployeeStore(Guid employeeId, Guid storeId) => _employeeStores[employeeId] = storeId;

    public Task<ShiftAssignment?> GetAssignmentAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(
                _rows.TryGetValue((tenantScope.TenantId, employeeId, shiftDate), out var row) ? row : null);
        }
    }

    public Task SaveAssignmentAsync(TenantScope tenantScope, ShiftAssignment assignment, CancellationToken ct = default)
    {
        lock (_gate)
        {
            // UPSERT — (employee_id, shift_date) unikaldır.
            _rows[(assignment.TenantId, assignment.EmployeeId, assignment.ShiftDate)] = assignment;
        }
        return Task.CompletedTask;
    }

    public Task ClearAssignmentAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _rows.Remove((tenantScope.TenantId, employeeId, shiftDate));
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
        TenantScope tenantScope,
        DateOnly start,
        DateOnly end,
        IReadOnlyCollection<Guid>? storeIds = null,
        IReadOnlyCollection<Guid>? employeeIds = null,
        bool includeStorelessEmployees = false,
        CancellationToken ct = default)
    {
        lock (_gate)
        {
            var query = _rows.Values.Where(r => r.ShiftDate >= start && r.ShiftDate <= end);

            // Root scope cross-tenant oxuyur (vendor auditi); adi scope öz tenant-ı ilə süzülür.
            if (!tenantScope.IsRoot)
                query = query.Where(r => r.TenantId == tenantScope.TenantId);

            if (employeeIds is { Count: > 0 })
            {
                var wanted = new HashSet<Guid>(employeeIds);
                query = query.Where(r => wanted.Contains(r.EmployeeId));
            }

            if (storeIds is { Count: > 0 })
            {
                var wanted = new HashSet<Guid>(storeIds);
                query = query.Where(r =>
                    _employeeStores.TryGetValue(r.EmployeeId, out var store) && wanted.Contains(store));
            }

            return Task.FromResult<IReadOnlyList<ShiftAssignment>>(
                query.OrderBy(r => r.ShiftDate).ThenBy(r => r.EmployeeId).ToList());
        }
    }
}

// ─────────────────────────── SHIFT SWAP ─────────────────────────── //

/// <summary><c>shift_swap_requests</c>-in in-memory ekvivalenti.</summary>
public sealed class InMemoryShiftSwapRepository : IShiftSwapRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Id), ShiftSwapRequest> _rows = new();

    public Task<ShiftSwapRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default) =>
        Task.FromResult(_rows.TryGetValue((tenantId, requestId), out var row) ? row : null);

    public Task SaveAsync(ShiftSwapRequest request, CancellationToken ct = default)
    {
        _rows[(request.TenantId, request.Id)] = request;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ShiftSwapRequest>> ListPendingAsync(
        Guid tenantId, Guid? storeId = null, CancellationToken ct = default)
    {
        var rows = _rows.Values
            .Where(r => r.TenantId == tenantId && r.Status == SwapStatus.PendingApproval)
            .Where(r => storeId is null || r.StoreId == storeId)
            .OrderBy(r => r.CreatedAt)
            .ToList();
        return Task.FromResult<IReadOnlyList<ShiftSwapRequest>>(rows);
    }

    public Task<IReadOnlyList<ShiftSwapRequest>> ListForEmployeeAsync(
        Guid tenantId, Guid employeeId, int limit, CancellationToken ct = default)
    {
        var rows = _rows.Values
            .Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(Math.Max(0, limit))
            .ToList();
        return Task.FromResult<IReadOnlyList<ShiftSwapRequest>>(rows);
    }

    public Task<ShiftSwapRequest?> FindOpenForDateAsync(
        Guid tenantId, Guid employeeId, DateOnly targetDate, CancellationToken ct = default)
    {
        var row = _rows.Values.FirstOrDefault(r =>
            r.TenantId == tenantId &&
            r.EmployeeId == employeeId &&
            r.TargetDate == targetDate &&
            r.Status == SwapStatus.PendingApproval);
        return Task.FromResult(row);
    }
}

// ─────────────────────────── BİLDİRİŞ / TOGGLE / İŞ REJİMİ ─────────────────────────── //

/// <summary>
/// Bildirişləri yaddaşda toplayan fallback — real kanal (in-app + e-poçt) qoşulmayanda
/// axının dayanmaması üçün. Yazılan sətirlər testdə yoxlana bilər.
/// </summary>
public sealed class InMemoryShiftConflictNotifier : IShiftConflictNotifier
{
    private readonly List<string> _sent = new();
    private readonly object _gate = new();

    public IReadOnlyList<string> Sent
    {
        get { lock (_gate) { return _sent.ToList(); } }
    }

    public Task NotifyScheduleConflictAsync(Guid tenantId, string bodyAz, CancellationToken ct = default)
    {
        lock (_gate) { _sent.Add($"{tenantId}|{bodyAz}"); }
        return Task.CompletedTask;
    }
}

/// <inheritdoc cref="InMemoryShiftConflictNotifier"/>
public sealed class InMemoryShiftSwapNotifier : IShiftSwapNotifier
{
    private readonly List<string> _sent = new();
    private readonly object _gate = new();

    public IReadOnlyList<string> Sent
    {
        get { lock (_gate) { return _sent.ToList(); } }
    }

    public Task NotifySwapPendingAsync(Guid tenantId, DateOnly targetDate, string reasonAz, CancellationToken ct = default)
    {
        lock (_gate) { _sent.Add($"pending|{tenantId}|{targetDate:yyyy-MM-dd}|{reasonAz}"); }
        return Task.CompletedTask;
    }

    public Task NotifySwapDecidedAsync(
        Guid tenantId, Guid employeeId, bool approved, DateOnly targetDate,
        string? decisionReason, bool isCritical, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _sent.Add($"decided|{tenantId}|{employeeId}|{approved}|{targetDate:yyyy-MM-dd}|" +
                      $"{decisionReason}|critical={isCritical}");
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Feature Toggle fallback-ı: açıqca söndürülməyən modul AÇIQ sayılır. Toggle sətri
/// oxunmaması işçinin sorğu göndərməsini dayandırmamalıdır (fail-open — modul söndürmə
/// QƏSDLİ admin qərarıdır, konfiqurasiya boşluğu deyil).
/// </summary>
public sealed class InMemoryFeatureModuleToggles : IFeatureModuleToggles
{
    private readonly ConcurrentDictionary<(Guid Tenant, string Module), bool> _states = new();

    public void Set(Guid tenantId, string moduleKey, bool enabled) => _states[(tenantId, moduleKey)] = enabled;

    public Task<bool> IsEnabledAsync(TenantScope tenantScope, string moduleKey, CancellationToken ct = default) =>
        Task.FromResult(!_states.TryGetValue((tenantScope.TenantId, moduleKey), out var enabled) || enabled);
}

/// <summary>
/// İş Rejimi → sabit saat aralığı fallback-ı. Seed edilməmiş rejim üçün <c>null</c> qaytarır:
/// #14 qaydalarından yalnız «ardıcıl iş günü» qiymətləndirilir, digər ikisi susur (fail-open).
/// </summary>
public sealed class InMemoryWorkModeScheduleReader : IWorkModeScheduleReader
{
    private readonly ConcurrentDictionary<Guid, ShiftSchedule> _schedules = new();

    public void Seed(Guid workModeId, ShiftSchedule schedule) => _schedules[workModeId] = schedule;

    public Task<ShiftSchedule?> GetScheduleAsync(
        TenantScope tenantScope, Guid workModeId, CancellationToken ct = default) =>
        Task.FromResult(_schedules.TryGetValue(workModeId, out var schedule) ? schedule : null);
}
