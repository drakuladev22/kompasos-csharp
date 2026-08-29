using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Dashboards;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 6 — Panel Qurucusu. Python <c>dashboard_layout.py</c> köçürməsi.
/// <para><b>Baxış (<see cref="ViewForAsync"/>) flag tələb ETMİR</b> — hər istifadəçi öz panelini
/// görməlidir. Yalnız DÜZÜLÜŞÜ DƏYİŞMƏK <see cref="Permission.CanEditDashboardWidgets"/> istəyir.</para>
/// <para><b>İcazəsiz açar süzülür:</b> köhnə düzülüş modul söndürüləndə həmin bölməni yenidən
/// açmamalıdır. Ekran + burada iki qat qapı — hər ikisi lazımdır.</para>
/// </summary>
public sealed class DashboardLayoutUseCase
{
    private readonly IEmployeeRepository _employees;
    private readonly IDashboardLayoutStore _store;
    private readonly IDashboardCatalogProvider _catalog;
    private readonly IDashboardLayoutLimits _limits;

    public DashboardLayoutUseCase(
        IEmployeeRepository employees,
        IDashboardLayoutStore store,
        IDashboardCatalogProvider catalog,
        IDashboardLayoutLimits limits)
    {
        _employees = employees;
        _store = store;
        _catalog = catalog;
        _limits = limits;
    }

    public async Task<DashboardView> ViewForAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var actor = await _employees.GetByIdAsync(tenantId, actorId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Aktor tapılmadı.");
        var columns = await _limits.GetGridColumnsAsync(tenantId, ct).ConfigureAwait(false);
        var full = await _catalog.GetCatalogAsync(tenantId, ct).ConfigureAwait(false);

        // Kataloq süzülür (görmək = səlahiyyət).
        var available = full.Where(w => IsVisible(actor, w)).ToList();
        var allowed = new HashSet<string>(available.Select(w => w.Key), StringComparer.Ordinal);

        var stored = await _store.LoadAsync(TenantScope.Create(tenantId), actorId, ct).ConfigureAwait(false);
        var isDefault = stored is null;
        var rawEntries = stored is null
            ? available.Select(w => w.Key).ToList()
            : stored.ToList();
        var parsed = rawEntries.Select(DashboardLayoutCatalog.SplitEntry).ToList();
        // Kataloqda olmayan açar süzülür.
        parsed = parsed.Where(p => allowed.Contains(p.Key)).ToList();
        // Yeni əlavə olunmuş widget sona düşür.
        var known = parsed.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var w in available)
            if (!known.Contains(w.Key))
                parsed.Add((w.Key, null));

        var order = parsed.Select(p => p.Key).ToList();
        HashSet<string> visible;
        if (stored is null)
            visible = new HashSet<string>(allowed);
        else
        {
            var storedKeys = new HashSet<string>(
                stored.Select(e => DashboardLayoutCatalog.SplitEntry(e).Key), StringComparer.Ordinal);
            visible = new HashSet<string>(order.Where(k => storedKeys.Contains(k)));
        }
        var placements = DashboardLayoutCatalog.Normalize(parsed, columns);
        return new DashboardView(available, order, visible, isDefault, placements, columns);
    }

    public async Task<DashboardView> SaveAsync(
        Guid tenantId, Guid actorId, IReadOnlyList<string> layout, CancellationToken ct = default)
    {
        var actor = await _employees.GetByIdAsync(tenantId, actorId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Aktor tapılmadı.");
        if (!actor.HasPermission(Permission.CanEditDashboardWidgets, DateTimeOffset.UtcNow))
            throw new UnauthorizedAccessException(
                "Panel düzülüşünü dəyişmək üçün «can_edit_dashboard_widgets» səlahiyyəti yoxdur.");

        var view = await ViewForAsync(tenantId, actorId, ct).ConfigureAwait(false);
        var allowed = new HashSet<string>(view.Available.Select(w => w.Key), StringComparer.Ordinal);
        var cleaned = new List<(string Key, (int Row, int Column, int Span)? Placement)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hasGrid = false;
        foreach (var entry in layout)
        {
            var (key, placement) = DashboardLayoutCatalog.SplitEntry(entry);
            if (!allowed.Contains(key)) continue;   // icazəsiz açar sükutla atılır (son qapı)
            if (!seen.Add(key)) continue;
            cleaned.Add((key, placement));
            if (placement is not null) hasGrid = true;
        }
        var placements = DashboardLayoutCatalog.Normalize(cleaned, view.Columns);
        // Saxlanma forması girişə görə seçilir — köhnə oxucular sınmasın deyə.
        var storedForm = hasGrid
            ? placements.Select(p => p.Encode()).ToList()
            : cleaned.Select(c => c.Key).ToList();
        await _store.SaveAsync(TenantScope.Create(tenantId), actorId, storedForm, ct).ConfigureAwait(false);

        var visible = cleaned.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        var order = cleaned.Select(c => c.Key).Concat(view.Order.Where(k => !seen.Contains(k))).ToList();
        return new DashboardView(view.Available, order, visible, isDefault: false, placements, view.Columns);
    }

    public async Task<DashboardView> ResetAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var actor = await _employees.GetByIdAsync(tenantId, actorId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Aktor tapılmadı.");
        if (!actor.HasPermission(Permission.CanEditDashboardWidgets, DateTimeOffset.UtcNow))
            throw new UnauthorizedAccessException(
                "Panel düzülüşünü dəyişmək üçün «can_edit_dashboard_widgets» səlahiyyəti yoxdur.");

        var view = await ViewForAsync(tenantId, actorId, ct).ConfigureAwait(false);
        var defaults = view.Available.Select(w => w.Key).ToList();
        // Defolt = xətti = tək sütun. Kodlaşdırılmadan yazılır (bax modul başlığı).
        await _store.SaveAsync(TenantScope.Create(tenantId), actorId, defaults, ct).ConfigureAwait(false);
        var placements = DashboardLayoutCatalog.Normalize(
            defaults.Select<string, (string, (int, int, int)?)>(k => (k, null)), view.Columns);
        return new DashboardView(view.Available, defaults, defaults.ToHashSet(StringComparer.Ordinal),
            isDefault: true, placements, view.Columns);
    }

    private static bool IsVisible(Employee actor, DashboardWidget widget)
    {
        if (widget.RequiredFlag is null) return true;
        if (!TryMapFlag(widget.RequiredFlag, out var permission)) return true;
        return actor.HasPermission(permission, DateTimeOffset.UtcNow);
    }

    private static bool TryMapFlag(string dbKey, out Permission permission)
    {
        // PermissionCatalog snake_case → enum çevirməsi.
        foreach (Permission p in Enum.GetValues(typeof(Permission)))
        {
            if (string.Equals(PermissionCatalog.DbKey(p), dbKey, StringComparison.OrdinalIgnoreCase))
            {
                permission = p;
                return true;
            }
        }
        permission = default;
        return false;
    }
}

public interface IDashboardLayoutStore
{
    /// <summary><c>null</c> → istifadəçi heç vaxt qurmayıb (defolt). <c>[]</c> → hamısını gizlədib.</summary>
    [Obsolete("Wave 10: TenantScope overload istifadə et — RLS bağlantıda GUC ilə qurulur")]
    Task<IReadOnlyList<string>?> LoadAsync(Guid employeeId, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et — RLS bağlantıda GUC ilə qurulur")]
    Task SaveAsync(Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu oxu — bağlantı GUC qurulur (RLS).</summary>
    Task<IReadOnlyList<string>?> LoadAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return LoadAsync(employeeId, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu yazma.</summary>
    Task SaveAsync(TenantScope tenantScope, Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(employeeId, layout, ct);
#pragma warning restore CS0618
    }
}

public interface IDashboardCatalogProvider
{
    Task<IReadOnlyList<DashboardWidget>> GetCatalogAsync(Guid tenantId, CancellationToken ct = default);
}

public interface IDashboardLayoutLimits
{
    Task<int> GetGridColumnsAsync(Guid tenantId, CancellationToken ct = default);
}
