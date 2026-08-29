using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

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

    private string? _valueColumn; // cache: system_limits-in dəyər sütununun faktiki adı
    private bool? _hasTenantColumn; // cache: sxemada `tenant_id` mövcuddursa true

    /// <summary>
    /// Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant leak riski var. Backwards-compat üçün
    /// yeni tenant-aware overload-a <see cref="TenantScope.Root"/> ilə düşür (filter atılır).
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        GetAsync(TenantScope.Root, key, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu oxu. Sxema-adaptiv: bəzi tenant miqrasiyalarında <c>system_limits</c>
    /// <c>tenant_id</c> sütununa malik deyil (qlobal defolt cədvəli) — bu halda filter atılır
    /// (mövcud davranış qorunur). Sütun mövcuddursa Root scope halında tenant filter atılır,
    /// adi scope halında <c>AND tenant_id = @tenantId</c> tətbiq edilir (SPEC L353 RLS policy).
    /// </summary>
    public async Task<string?> GetAsync(TenantScope tenantScope, string key, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var col = await DiscoverValueColumnAsync(conn, cancellationToken).ConfigureAwait(false);
        if (col is null) return null;

        var hasTenant = await DiscoverTenantColumnAsync(conn, cancellationToken).ConfigureAwait(false);
        // Sütun yoxdursa qlobal-defolt sxeması sayılır — filter atılır, mövcud davranış qorunur.
        // Sütun VAR-sa Root scope halında @tenantId NULL göndərilir, planlaşdırıcı ikinci qolu buraxır.
        var whereTenant = hasTenant
            ? " AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)"
            : string.Empty;

        await using var cmd = new NpgsqlCommand(
            $"SELECT {col} FROM kompasos.system_limits WHERE key = @k{whereTenant}", conn);
        cmd.Parameters.AddWithValue("@k", key);
        if (hasTenant)
        {
            cmd.Parameters.Add("@tenantId", NpgsqlTypes.NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        }
        var r = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return r?.ToString();
    }

    private async Task<bool> DiscoverTenantColumnAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_hasTenantColumn is bool cached) return cached;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.columns
                             WHERE table_schema='kompasos' AND table_name='system_limits'
                               AND column_name='tenant_id')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _hasTenantColumn = exists;
        return exists;
    }

    public async Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default)
    {
        // App-səviyyəli hardlock: yalnız Root
        if (actorRole != SystemRole.Root)
        {
            _log.LogWarning("Root Control SET rədd — aktor Root deyil: {Actor} ({Role})", actorId, actorRole);
            return false;
        }

        // PERF: əvvəllər GetAsync + SET iki ayrı bağlantı açırdı. İndi tək bağlantı üzərində
        // əvvəlki dəyəri oxuyub, sonra UPSERT edirik — DB round-trip yarıya endi.
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var col = await DiscoverValueColumnAsync(conn, cancellationToken).ConfigureAwait(false);
        if (col is null)
        {
            _log.LogWarning("system_limits-də uyğun dəyər sütunu tapılmadı — SET buraxılır.");
            return false;
        }

        string? previous;
        await using (var readCmd = new NpgsqlCommand(
            $"SELECT {col} FROM kompasos.system_limits WHERE key = @k", conn))
        {
            readCmd.Parameters.AddWithValue("@k", key);
            var r = await readCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            previous = r?.ToString();
        }

        await using var cmd = new NpgsqlCommand(
            $@"INSERT INTO kompasos.system_limits (key, {col})
               VALUES (@k, @v)
               ON CONFLICT (key) DO UPDATE SET {col} = @v", conn);
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", rawValue);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync($"root_control.set:{key}:{previous}→{rawValue}", actorId, TenantScope.Root, cancellationToken).ConfigureAwait(false);
        return affected > 0;
    }

    /// <summary>
    /// <c>system_limits</c>-də dəyər saxlayan sütunu tapır. Fərqli SPEC versiyaları
    /// <c>current_value</c>, <c>value</c>, <c>value_json</c>, <c>value_text</c>, <c>data</c> istifadə edir.
    /// </summary>
    private async Task<string?> DiscoverValueColumnAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_valueColumn is not null) return _valueColumn;
        await using var cmd = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='system_limits'", conn);
        var candidates = new[] { "current_value", "value", "value_text", "value_json", "raw_value", "data" };
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) found.Add(r.GetString(0));
        foreach (var c in candidates)
            if (found.Contains(c)) { _valueColumn = c; return c; }
        return null;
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
