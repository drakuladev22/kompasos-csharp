using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 3 — <see cref="IEmployeeCredentialsStore"/> tenant DB üzərində.
/// Sütunlar SPEC-in <c>employees</c> sxemasına uyğundur.
/// </summary>
public sealed class SupabaseEmployeeCredentialsStore : IEmployeeCredentialsStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeCredentialsStore> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    public SupabaseEmployeeCredentialsStore(IConfigManager config, ILogger<SupabaseEmployeeCredentialsStore> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _initGate.Release(); }
    }

    public async Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, pin_hash, totp_secret, failed_pin_attempts, pin_locked_until, is_active
              FROM kompasos.employees WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("@id", employeeId);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new EmployeeCredentials(
            EmployeeId: r.GetGuid(0),
            PinHash: r.IsDBNull(1) ? null : r.GetString(1),
            TotpSecret: r.IsDBNull(2) ? null : r.GetString(2),
            FailedAttempts: r.IsDBNull(3) ? 0 : r.GetInt32(3),
            LockedUntilUtc: r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
            IsDeactivated: !r.GetBoolean(5));
    }

    public async Task UpdateAttemptsAsync(Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.employees SET failed_pin_attempts = @f, pin_locked_until = @l WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("@id", employeeId);
        cmd.Parameters.AddWithValue("@f", failedAttempts);
        var lockedParam = cmd.Parameters.Add("@l", NpgsqlTypes.NpgsqlDbType.TimestampTz);
        lockedParam.Value = (object?)lockedUntilUtc ?? DBNull.Value;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
