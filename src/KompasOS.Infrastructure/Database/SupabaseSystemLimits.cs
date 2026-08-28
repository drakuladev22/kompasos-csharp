using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="ISystemLimits"/>-in Postgres implementasiyası — <c>kompasos.system_limits</c>
/// cədvəlindən oxu, <see cref="DefaultLimits"/> ilə fallback, 60 saniyəlik yaddaş keş-i.
/// <para>
/// SXEMA-ADAPTİV: açar sütununun adı <c>limit_key</c> və ya <c>key</c>, dəyər sütununun adı
/// <c>value</c>, <c>current_value</c> və ya <c>string_value</c> ola bilər. Cədvəl skeletindəki
/// fərqli tenant sxemlərini information_schema üzərindən aşkarlayırıq.
/// </para>
/// <para>
/// KEŞ SƏBƏBİ: Root Panel ekranı 231 açarı bir dəfəyə oxuyur; hər açar üçün ayrı sorğu
/// panelin açılışını dəqiqələrlə uzadardı. Yazı (<c>SupabaseRootControlService.SetAsync</c>)
/// keşi öz üzərində invalidləşdirmir — keş TTL ilə sürünüb yenilənir (60 s ilə "eventual").
/// Sərtdəqiq oxu tələb olunan yerdə <see cref="Invalidate"/> əl ilə çağırıla bilər.
/// </para>
/// </summary>
public sealed class SupabaseSystemLimits : ISystemLimits
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSystemLimits> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    private readonly Dictionary<SystemLimitKey, (string Value, DateTime FetchedAtUtc)> _cache = new();
    private readonly object _cacheLock = new();

    private string? _keyColumn;
    private string? _valueColumn;

    public SupabaseSystemLimits(IConfigManager config, ILogger<SupabaseSystemLimits> log)
    {
        _config = config;
        _log = log;
    }

    public void Invalidate()
    {
        lock (_cacheLock) _cache.Clear();
    }

    public async ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        var raw = await FetchRawAsync(key, cancellationToken).ConfigureAwait(false);
        return raw ?? DefaultLimits.Get(key) ?? string.Empty;
    }

    public async ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        var raw = await FetchRawAsync(key, cancellationToken).ConfigureAwait(false)
                  ?? DefaultLimits.Get(key);
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
        // Fallback-i də parse edə bilməsək 0 qaytarırıq (audit log-a düşəcək çağıran tərəfdən).
        _log.LogWarning("system_limits açarı {Key} tam ədəd kimi oxunmadı: '{Raw}' — 0-a düşür.", key, raw);
        return 0;
    }

    public async ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        var raw = await FetchRawAsync(key, cancellationToken).ConfigureAwait(false)
                  ?? DefaultLimits.Get(key);
        if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return v;
        _log.LogWarning("system_limits açarı {Key} onluq kimi oxunmadı: '{Raw}' — 0-a düşür.", key, raw);
        return 0m;
    }

    public async ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        var raw = (await FetchRawAsync(key, cancellationToken).ConfigureAwait(false)
                  ?? DefaultLimits.Get(key) ?? string.Empty).Trim().ToLowerInvariant();
        return raw is "1" or "true" or "yes" or "on";
    }

    private async Task<string?> FetchRawAsync(SystemLimitKey key, CancellationToken cancellationToken)
    {
        // 1) Keş
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var entry) &&
                DateTime.UtcNow - entry.FetchedAtUtc < CacheTtl)
                return entry.Value;
        }

        // 2) DB
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (!await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false)) return null;

        await using var cmd = new NpgsqlCommand(
            $"SELECT {_valueColumn} FROM kompasos.system_limits WHERE {_keyColumn} = @k", conn);
        cmd.Parameters.AddWithValue("@k", key.ToDbKey());
        var raw = (await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();

        if (raw is not null)
        {
            lock (_cacheLock) _cache[key] = (raw, DateTime.UtcNow);
        }
        return raw;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken cancellationToken)
    {
        if (_source is not null) return _source;
        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
            {
                _log.LogWarning("Postgres DSN yoxdur — SystemLimits yalnız DefaultLimits-dən oxuyacaq.");
                return null;
            }
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _initGate.Release(); }
    }

    /// <summary>
    /// Faktiki açar/dəyər sütunlarının adını tap. Bir dəfə həll olunur və keşlənir.
    /// Tapıla bilməzsə <c>false</c> — çağıran DEFAULT_LIMITS-ə düşəcək.
    /// </summary>
    private async Task<bool> DiscoverColumnsAsync(NpgsqlConnection conn, CancellationToken cancellationToken)
    {
        if (_keyColumn is not null && _valueColumn is not null) return true;

        await using var cmd = new NpgsqlCommand(
            @"SELECT column_name FROM information_schema.columns
              WHERE table_schema = 'kompasos' AND table_name = 'system_limits'", conn);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                columns.Add(r.GetString(0));
        }
        if (columns.Count == 0)
        {
            _log.LogWarning("kompasos.system_limits cədvəli tapılmadı.");
            return false;
        }

        // Python miqrasiyaları `limit_key` istifadə edir; erkən C# port-u `key` yazmışdı.
        _keyColumn = columns.Contains("limit_key") ? "limit_key"
                   : columns.Contains("key")        ? "key"
                   : null;
        _valueColumn = columns.Contains("value")         ? "value"
                     : columns.Contains("current_value") ? "current_value"
                     : columns.Contains("string_value")  ? "string_value"
                     : null;

        if (_keyColumn is null || _valueColumn is null)
        {
            _log.LogWarning("system_limits sxemi tanınmadı — sütunlar: [{Cols}]", string.Join(", ", columns));
            return false;
        }
        return true;
    }
}
