using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

public sealed class SupabaseEmployeeDirectory : IEmployeeDirectory
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeDirectory> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // PERF: sxema runtime-də dəyişmir — kolonlar bir dəfə DB-dən oxunub cache edilir.
    // Əvvəllər hər ListActiveAsync() üçün əlavə information_schema round-trip olurdu.
    private volatile HashSet<string>? _cachedColumns;
    // PERF: nameExpr də sabit qalır (kolonlar dəyişmirsə) — SQL string yenidən qurulmasın.
    // Wave 7: sxemada `tenant_id` sütunu olub-olmaması SQL-in şəklini dəyişir — iki
    // ayrı cache açarı saxlanılır (tenant-scope-lu və tenant-siz köhnə çağırış).
    private string? _cachedSqlWithTenant;
    private string? _cachedSqlNoTenant;
    private bool _hasTenantColumn;

    public SupabaseEmployeeDirectory(IConfigManager config, ILogger<SupabaseEmployeeDirectory> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant sızma riski var.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
        ListActiveAsync(TenantScope.Root, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu oxu. Sxema-adaptiv: bəzi legacy tenant miqrasiyalarında
    /// <c>kompasos.employees</c> hələ <c>tenant_id</c> sütununa malik deyil — bu halda filter
    /// atılır, mövcud davranış (RLS-ə tabe) qorunur. Sütun mövcuddursa Root scope halında
    /// <c>@tenantId</c> NULL göndərilir və planlaşdırıcı ikinci qolu buraxır; adi scope halında
    /// <c>WHERE tenant_id = @tenantId</c> tətbiq edilir (SPEC L353 RLS policy ilə uyğun).
    /// </summary>
    public async Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<EmployeeSummary>();
        var list = new List<EmployeeSummary>();
        try
        {
            await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            await EnsureSqlCacheAsync(conn, cancellationToken).ConfigureAwait(false);
            var sql = _hasTenantColumn ? _cachedSqlWithTenant! : _cachedSqlNoTenant!;

            await using var cmd = new NpgsqlCommand(sql, conn);
            if (_hasTenantColumn)
            {
                // Root scope: NULL göndər → filter praktik olaraq keçilir.
                cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                    tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            }
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = r.GetGuid(0);
                var name = r.IsDBNull(1) ? id.ToString() : r.GetString(1);
                var role = ParseRole(r.GetString(2));
                var position = r.IsDBNull(3) ? null : r.GetString(3);
                var storeId = r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4);
                list.Add(new EmployeeSummary(id, name, role, position, storeId));
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı alınmadı — RLS və ya sxema uyğunsuzluğu ola bilər.");
        }
        return list;
    }

    private async Task EnsureSqlCacheAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_cachedSqlWithTenant is not null && _cachedSqlNoTenant is not null) return;

        var columns = _cachedColumns
            ?? await DiscoverColumnsAsync(conn, ct).ConfigureAwait(false);
        _cachedColumns = columns;
        _hasTenantColumn = columns.Contains("tenant_id");

        // Ada uyğun ən yaxşı sütunu seç: full_name → display_name → name → first+last → username → id
        string nameExpr;
        if (columns.Contains("full_name")) nameExpr = "full_name";
        else if (columns.Contains("display_name")) nameExpr = "display_name";
        else if (columns.Contains("name")) nameExpr = "name";
        else if (columns.Contains("first_name") && columns.Contains("last_name"))
            nameExpr = "COALESCE(first_name || ' ' || last_name, first_name, last_name)";
        else if (columns.Contains("username")) nameExpr = "username";
        else nameExpr = "id::text";

        var positionExpr = columns.Contains("position") ? "position" : "NULL::text";
        var hasIsActive = columns.Contains("is_active");
        // role sütununun adı fərqli olabilər (role, role_code, system_role)
        var roleExpr = columns.Contains("role") ? "role"
            : columns.Contains("role_code") ? "role_code"
            : columns.Contains("system_role") ? "system_role"
            : "'SELLER'::text";
        // ui-p1 tələbi (EmployeesListView "Mağaza" sütunu, bax IEmployeeDirectory.cs
        // EmployeeSummary.StoreId şərhi) — sütun yoxdursa NULL, boş siyahı YOX.
        var storeIdExpr = columns.Contains("store_id") ? "store_id" : "NULL::uuid";

        var selectExpr = $"SELECT id, COALESCE({nameExpr}, id::text), {roleExpr}, {positionExpr}, {storeIdExpr} " +
                         $"FROM kompasos.employees";
        var orderLimit = " ORDER BY 2 LIMIT 200";

        // Tenant-siz variant köhnə obsoleted qol üçün saxlanılır.
        _cachedSqlNoTenant = selectExpr + (hasIsActive ? " WHERE is_active = TRUE" : string.Empty) + orderLimit;

        if (_hasTenantColumn)
        {
            // Root scope üçün NULL-OR-match — planner ikinci qolu tenantId NULL-da buraxır.
            var where = hasIsActive
                ? " WHERE is_active = TRUE AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)"
                : " WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";
            _cachedSqlWithTenant = selectExpr + where + orderLimit;
        }
        else
        {
            // Sütun yoxdursa filter parametri də verilmir — bir SQL variantı işlədilir.
            _cachedSqlWithTenant = _cachedSqlNoTenant;
        }
    }

    private static async Task<HashSet<string>> DiscoverColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='employees'", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            set.Add(r.GetString(0));
        return set;
    }

    private static SystemRole ParseRole(string dbRole) => dbRole?.ToUpperInvariant() switch
    {
        "ROOT" => SystemRole.Root,
        "CEO" => SystemRole.Ceo,
        "ADMIN" => SystemRole.Admin,
        "HR_ADMIN" => SystemRole.HrAdmin,
        "STORE_MANAGER" => SystemRole.StoreManager,
        "CAMERA_OPERATOR" => SystemRole.CameraOperator,
        _ => SystemRole.Seller
    };

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }
}
