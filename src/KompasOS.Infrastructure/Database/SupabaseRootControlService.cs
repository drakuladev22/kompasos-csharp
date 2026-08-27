using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 6 — <c>kompasos.system_limits</c> cədvəlindən oxu/yaz.
/// Yalnız Root dəyər dəyişə bilər (<see cref="Permission.CanManageSystemLimits"/> = ROOT_ONLY).
/// Hər dəyişiklik audit_log-a əvvəl/sonra ilə yazılır.
/// </summary>
public sealed class SupabaseRootControlService : IRootControlService
{
    private readonly IConfigManager _config;
    private readonly IAuditLog _audit;
    private readonly ILogger<SupabaseRootControlService> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseRootControlService(IConfigManager config, IAuditLog audit, ILogger<SupabaseRootControlService> log)
    {
        _config = config;
        _audit = audit;
        _log = log;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT current_value FROM kompasos.system_limits WHERE key = @k", conn);
        cmd.Parameters.AddWithValue("@k", key);
        var r = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return r?.ToString();
    }

    public async Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default)
    {
        // App-səviyyəli hardlock: yalnız Root
        if (actorRole != SystemRole.Root)
        {
            _log.LogWarning("Root Control SET rədd — aktor Root deyil: {Actor} ({Role})", actorId, actorRole);
            return false;
        }

        var previous = await GetAsync(key, cancellationToken).ConfigureAwait(false);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.system_limits (key, current_value)
              VALUES (@k, @v)
              ON CONFLICT (key) DO UPDATE SET current_value = @v", conn);
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", rawValue);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync($"root_control.set:{key}:{previous}→{rawValue}", actorId, cancellationToken).ConfigureAwait(false);
        return affected > 0;
    }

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
