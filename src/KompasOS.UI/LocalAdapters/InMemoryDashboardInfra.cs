using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Dashboards;
using KompasOS.Core.UseCases;

namespace KompasOS.UI.LocalAdapters;

/// <summary>
/// SPEC bölmə 6 — Panel Qurucusu üçün müvəqqəti UI-tərəf stub-lar. Həqiqi impl (dashboard_widgets
/// və dashboard_layouts sxemasını oxuyan Npgsql adapter-i) hələ Infrastructure qatına düşməyib —
/// data agent onları yazdıqda DI qeydini dəyişməklə keçid tamamlanır.
/// </summary>
public sealed class InMemoryDashboardCatalogProvider : IDashboardCatalogProvider
{
    public Task<IReadOnlyList<DashboardWidget>> GetCatalogAsync(Guid tenantId, CancellationToken ct = default)
    {
        var widgets = new List<DashboardWidget>
        {
            new("kpi.active-workers", "Aktiv işçilər", "Bu gün klok-in etmiş işçi sayı"),
            new("chart.fines-30d", "Cərimə tendensiyası (30 gün)", "Gündəlik cərimə sayı",
                RequiredFlag: PermissionCatalog.DbKey(Permission.CanPublishFines)),
            new("kpi.pending-approvals", "Təsdiq gözləyənlər", "Növbədəki attendance/leave təsdiqləri"),
            new("chart.overtime", "Overtime saatları", "Son 7 gün overtime toplusu",
                RequiredFlag: PermissionCatalog.DbKey(Permission.CanFillDailyAttendance)),
            new("gauge.support-sla", "Support SLA", "Cavabsız açıq müraciətlər",
                RequiredFlag: PermissionCatalog.DbKey(Permission.CanContactSupport)),
            new("kpi.turnover-risk", "Turnover riski", "Yüksək riskli işçi sayı",
                RequiredFlag: PermissionCatalog.DbKey(Permission.CanViewEmployeeReports)),
        };
        return Task.FromResult<IReadOnlyList<DashboardWidget>>(widgets);
    }
}

public sealed class InMemoryDashboardLayoutStore : IDashboardLayoutStore
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<string>> _map = new();

    public Task<IReadOnlyList<string>?> LoadAsync(Guid employeeId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>?>(_map.TryGetValue(employeeId, out var v) ? v : null);

    public Task SaveAsync(Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default)
    {
        _map[employeeId] = new List<string>(layout);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryDashboardLayoutLimits : IDashboardLayoutLimits
{
    public Task<int> GetGridColumnsAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(3);
}
