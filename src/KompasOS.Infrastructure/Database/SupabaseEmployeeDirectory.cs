using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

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
    private string? _cachedSql;

    public SupabaseEmployeeDirectory(IConfigManager config, ILogger<SupabaseEmployeeDirectory> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<EmployeeSummary>();
        var list = new List<EmployeeSummary>();
        try
        {
            await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            var sql = _cachedSql;
            if (sql is null)
            {
                var columns = _cachedColumns
                    ?? await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false);
                _cachedColumns = columns;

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
                var activeFilter = columns.Contains("is_active") ? "WHERE is_active = TRUE" : "";
                // role sütununun adı fərqli olabilər (role, role_code, system_role)
                var roleExpr = columns.Contains("role") ? "role"
                    : columns.Contains("role_code") ? "role_code"
                    : columns.Contains("system_role") ? "system_role"
                    : "'SELLER'::text";
                // ui-p1 tələbi (EmployeesListView "Mağaza" sütunu, bax IEmployeeDirectory.cs
                // EmployeeSummary.StoreId şərhi) — sütun yoxdursa NULL, boş siyahı YOX.
                var storeIdExpr = columns.Contains("store_id") ? "store_id" : "NULL::uuid";

                sql = $"SELECT id, COALESCE({nameExpr}, id::text), {roleExpr}, {positionExpr}, {storeIdExpr} " +
                      $"FROM kompasos.employees {activeFilter} ORDER BY 2 LIMIT 200";
                _cachedSql = sql;
            }

            await using var cmd = new NpgsqlCommand(sql, conn);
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
