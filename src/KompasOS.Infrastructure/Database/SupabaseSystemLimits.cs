using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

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
/// <para>
/// <b>ŞİRKƏT ÜZRƏ BİR SORĞU (canlı ssenari, 2026-09-28):</b> keş açar-açar dolurdu və bazada
/// OLMAYAN açar (dəyər <see cref="DefaultLimits"/>-dən gəlir) heç keşlənmirdi — hər oxu yeni
/// gediş-gəliş idi. Baza Sinqapurdadır (pooler), «Fasiləyə çıx» isə 8 açar oxuyur: satıcı
/// düyməni basıb 10 saniyədən çox gözləyirdi. İndi şirkət scope-unda keş boşalanda şirkətin
/// BÜTÜN sətirləri bir sorğu ilə gəlir və 60 s saxlanılır — «açar yoxdur» cavabı da.
/// Root scope (bütün şirkətlər) və <c>tenant_id</c>-siz köhnə sxem açar-açar yolda qalır:
/// orada bir açara bir neçə sətir düşə bilər və «şirkətin cədvəli» anlayışı yoxdur.
/// </para>
/// </summary>
public sealed class SupabaseSystemLimits : ISystemLimits
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSystemLimits> _log;

    // Wave 7: keş açarı (tenantId, key) cütünə çevrildi — əks halda iki tenant-ın eyni açar üçün
    // fərqli dəyərləri bir-birinin üzərinə düşərdi. Root scope üçün Guid.Empty sentinel istifadə
    // olunur (TenantScope.Root sentinelinin özü keş açarında iştirak edir).
    private readonly Dictionary<(Guid TenantId, SystemLimitKey Key), (string Value, DateTime FetchedAtUtc)> _cache = new();
    private readonly Dictionary<Guid, (IReadOnlyDictionary<string, string> Values, DateTime FetchedAtUtc)> _tenantSnapshots = new();
    private readonly object _cacheLock = new();

    private string? _keyColumn;
    private string? _valueColumn;
    private bool? _hasTenantColumn;

    public SupabaseSystemLimits(IConfigManager config, ILogger<SupabaseSystemLimits> log)
    {
        _config = config;
        _log = log;
    }

    public void Invalidate()
    {
        lock (_cacheLock)
        {
            _cache.Clear();
            _tenantSnapshots.Clear();
        }
    }

    // Wave 7: köhnə tenant-siz qol — Root scope-a düşür (mövcud "global default" davranışı qorunur).
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default) =>
        GetStringAsync(TenantScope.Root, key, cancellationToken);

    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default) =>
        GetIntAsync(TenantScope.Root, key, cancellationToken);

    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default) =>
        GetDecimalAsync(TenantScope.Root, key, cancellationToken);

    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default) =>
        GetBoolAsync(TenantScope.Root, key, cancellationToken);

    public async ValueTask<string> GetStringAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        var raw = await FetchRawAsync(tenantScope, key, cancellationToken).ConfigureAwait(false);
        return raw ?? DefaultLimits.Get(key) ?? string.Empty;
    }

    public async ValueTask<int> GetIntAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        var raw = await FetchRawAsync(tenantScope, key, cancellationToken).ConfigureAwait(false)
                  ?? DefaultLimits.Get(key);
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
        _log.LogWarning("system_limits açarı {Key} tam ədəd kimi oxunmadı: '{Raw}' — 0-a düşür.", key, raw);
        return 0;
    }

    public async ValueTask<decimal> GetDecimalAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        var raw = await FetchRawAsync(tenantScope, key, cancellationToken).ConfigureAwait(false)
                  ?? DefaultLimits.Get(key);
        if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return v;
        _log.LogWarning("system_limits açarı {Key} onluq kimi oxunmadı: '{Raw}' — 0-a düşür.", key, raw);
        return 0m;
    }

    public async ValueTask<bool> GetBoolAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        var raw = (await FetchRawAsync(tenantScope, key, cancellationToken).ConfigureAwait(false)
                  ?? DefaultLimits.Get(key) ?? string.Empty).Trim().ToLowerInvariant();
        return raw is "1" or "true" or "yes" or "on";
    }

    private async Task<string?> FetchRawAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken)
    {
        // Wave 7: keş açarı (tenantId, key) — Root scope üçün TenantScope.Root.TenantId sentinel
        // istifadə olunur (Guid.Empty-dən fərqli, "bilərəkdən cross-tenant" mənasında).
        var cacheKey = (tenantScope.TenantId, key);

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(cacheKey, out var entry) &&
                DateTime.UtcNow - entry.FetchedAtUtc < CacheTtl)
                return entry.Value;
        }

        if (!tenantScope.IsRoot)
        {
            lock (_cacheLock)
            {
                if (_tenantSnapshots.TryGetValue(tenantScope.TenantId, out var snap) &&
                    DateTime.UtcNow - snap.FetchedAtUtc < CacheTtl)
                    return snap.Values.TryGetValue(key.ToDbKey(), out var v) ? v : null;
            }
        }

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (!await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false)) return null;

        if (!tenantScope.IsRoot && _hasTenantColumn == true)
        {
            var values = await LoadTenantSnapshotAsync(conn, tenantScope.TenantId, cancellationToken).ConfigureAwait(false);
            lock (_cacheLock) _tenantSnapshots[tenantScope.TenantId] = (values, DateTime.UtcNow);
            return values.TryGetValue(key.ToDbKey(), out var value) ? value : null;
        }

        // Sxema-adaptiv: legacy tenant miqrasiyalarında `tenant_id` sütunu yoxdursa filter
        // atılır (mövcud "global default cədvəli" davranışı qorunur). Sütun mövcuddursa Root
        // scope halında @tenantId NULL göndərilir və planlaşdırıcı ikinci qolu buraxır.
        var whereTenant = _hasTenantColumn == true
            ? $" AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)"
            : string.Empty;

        await using var cmd = new NpgsqlCommand(
            $"SELECT {_valueColumn} FROM kompasos.system_limits WHERE {_keyColumn} = @k{whereTenant}", conn);
        cmd.Parameters.AddWithValue("@k", key.ToDbKey());
        if (_hasTenantColumn == true)
        {
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        }
        var raw = (await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();

        if (raw is not null)
        {
            lock (_cacheLock) _cache[cacheKey] = (raw, DateTime.UtcNow);
        }
        return raw;
    }

    /// <summary>Şirkətin bütün açarları — sütun adları <see cref="DiscoverColumnsAsync"/>-in qapalı siyahısındandır.</summary>
    internal static string TenantSnapshotSql(string keyColumn, string valueColumn) =>
        $"SELECT {keyColumn}, {valueColumn} FROM kompasos.system_limits WHERE tenant_id = @tenantId";

    private async Task<IReadOnlyDictionary<string, string>> LoadTenantSnapshotAsync(
        NpgsqlConnection conn, Guid tenantId, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(TenantSnapshotSql(_keyColumn!, _valueColumn!), conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (r.IsDBNull(0)) continue;
            // Dəyər açar-açar yoldakı ExecuteScalar().ToString() ilə EYNİ çevrilir (NULL → "").
            values.TryAdd(r.GetValue(0).ToString()!, r.GetValue(1).ToString() ?? string.Empty);
        }
        return values;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken cancellationToken)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            {
                _log.LogWarning("Postgres DSN yoxdur — SystemLimits yalnız DefaultLimits-dən oxuyacaq.");
                return null;
            }
        return src;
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
        // `limit_value` BİRİNCİ yoxlanır — canlı sxemin (Python miqrasiyalarının qurduğu)
        // həqiqi adı budur; `limit_key` üçün də eyni üstünlük verilir (yuxarıda).
        //
        // BUG FIX: bu siyahıda əvvəl `limit_value` YOX idi. Cədvəldə `limit_key` tapılırdı,
        // dəyər sütunu isə tapılmırdı → metod `false` qaytarır, yəni ADAPTER TAMAMİLƏ
        // SÖNÜR. Nəticə: 23 Root parametrinin HEÇ BİRİ bazadan oxunmurdu, hamısı koddakı
        // fallback dəyərində qalırdı. Root panel dəyəri saxlayırdı, DB-də sətir dəyişirdi,
        // davranış isə dəyişmirdi — səhv «işləmir» kimi yox, «heç nə olmur» kimi görünürdü
        // və ona görə uzun müddət nəzərdən qaçdı. Jurnalda yeganə iz bir `LogWarning` idi.
        _valueColumn = columns.Contains("limit_value")   ? "limit_value"
                     : columns.Contains("value")         ? "value"
                     : columns.Contains("current_value") ? "current_value"
                     : columns.Contains("string_value")  ? "string_value"
                     : null;
        // Wave 7 — sxemada `tenant_id` sütununun mövcudluğunu birdəfəlik yadda saxla.
        _hasTenantColumn = columns.Contains("tenant_id");

        if (_keyColumn is null || _valueColumn is null)
        {
            _log.LogWarning("system_limits sxemi tanınmadı — sütunlar: [{Cols}]", string.Join(", ", columns));
            return false;
        }
        return true;
    }
}
