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
            await using var cmd = new NpgsqlCommand(
                @"SELECT id, COALESCE(full_name, first_name || ' ' || last_name, 'İşçi'), role, position
                  FROM kompasos.employees
                  WHERE is_active = TRUE
                  ORDER BY 2
                  LIMIT 200", conn);
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = r.GetGuid(0);
                var name = r.GetString(1);
                var role = ParseRole(r.GetString(2));
                var position = r.IsDBNull(3) ? null : r.GetString(3);
                list.Add(new EmployeeSummary(id, name, role, position));
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı alınmadı — RLS və ya sxema uyğunsuzluğu ola bilər.");
        }
        return list;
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
