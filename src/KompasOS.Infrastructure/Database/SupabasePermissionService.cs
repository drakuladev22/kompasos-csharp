using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 2 — <see cref="IPermissionService"/> tenant DB üzərində.
/// <list type="bullet">
/// <item>Cari icazəni <c>kompasos.v_effective_permissions</c> view-dan oxuyur (defolt + override).</item>
/// <item>Vermə/geri alma <see cref="PermissionGuard"/> ilə local yoxlanılır, sonra DB-yə yazılır;
///   DB tərəfindəki <c>enforce_permission_hardlock()</c> trigger-i əlavə müdafiə xəttidir.</item>
/// </list>
/// <para>
/// <b>Wave 8 B3 tenant izolyasiyası:</b> yeni TenantScope overload-ları
/// <see cref="TenantScopedNpgsqlSession"/> ilə <c>app.tenant_id</c> GUC-ını qurur,
/// SQL WHERE isə <c>(@tenantId::uuid IS NULL OR user_id IN (...tenant üzvləri...))</c> ilə
/// ikinci qat filter tətbiq edir. <c>v_effective_permissions</c> tenant sütununu ehtiva
/// etmirsə, biz <c>employees</c>-dən EXISTS ilə tenant tərkib yoxlaması edirik — sxema-adaptiv.
/// </para>
/// </summary>
public sealed class SupabasePermissionService : TenantScopedRepositoryBase, IPermissionService
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePermissionService> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    public SupabasePermissionService(IConfigManager config, ILogger<SupabasePermissionService> log)
    {
        _config = config;
        _log = log;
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
                _log.LogWarning("Postgres DSN yoxdur — PermissionService fail-closed rejimdə (bütün cavablar false).");
                return null;
            }
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _initGate.Release(); }
    }

    // ─────────────────────────── HasPermission ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default) =>
        HasPermissionAsync(TenantScope.Root, userId, permissionKey, cancellationToken);

    public async Task<bool> HasPermissionAsync(TenantScope tenantScope, Guid userId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return false;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        // v_effective_permissions view-u user_id qaytarır; tenant filter EMPLOYEES üzərindən EXISTS ilə —
        // sxema-adaptiv (view-də tenant_id sütunu ola bilər/olmaya bilər). Root scope halında
        // (@tenantId::uuid IS NULL) EXISTS şərti həmişə TRUE olur — vendor cross-tenant sorğusu.
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (
                SELECT 1 FROM kompasos.v_effective_permissions p
                WHERE p.user_id = @u AND p.flag_key = @k AND p.granted = TRUE
                  AND (@tenantId::uuid IS NULL OR EXISTS (
                        SELECT 1 FROM kompasos.employees e
                        WHERE e.id = p.user_id AND e.tenant_id = @tenantId))
              )", session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = userId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var r = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return r is bool b && b;
    }

    // ─────────────────────────── CanGrant ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
        CanGrantAsync(TenantScope.Root, actorId, targetId, permissionKey, cancellationToken);

    public async Task<bool> CanGrantAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var (actor, target) = await GetRolesAsync(tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
        if (actor is null || target is null) return false;

        if (!PermissionCatalog.ByDbKey.TryGetValue(permissionKey, out var permission))
        {
            _log.LogWarning("Naməlum icazə açarı: {Key}", permissionKey);
            return false;
        }
        var decision = PermissionGuard.CanGrant(actor.Value, actorId, target.Value, targetId, permission);
        if (!decision.IsAllowed)
        {
            _log.LogInformation("CanGrant rədd: reason={Code}, msg={Msg}", decision.ReasonCode, decision.Message);
        }
        return decision.IsAllowed;
    }

    // ─────────────────────────── Grant ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
        GrantPermissionAsync(TenantScope.Root, actorId, targetId, permissionKey, cancellationToken);

    public async Task GrantPermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        // PERF: tək bağlantı üzərində rol oxu + INSERT edilir — DB round-trip yarıya endi.
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Config yoxdur — grant edilə bilməz.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(session.Connection, tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
        if (actor is null || target is null)
            throw new InvalidOperationException("Rollar oxunmadı — grant rədd edildi.");

        if (!PermissionCatalog.ByDbKey.TryGetValue(permissionKey, out var permission))
        {
            _log.LogWarning("Naməlum icazə açarı: {Key}", permissionKey);
            throw new InvalidOperationException("Naməlum icazə açarı.");
        }
        var decision = PermissionGuard.CanGrant(actor.Value, actorId, target.Value, targetId, permission);
        if (!decision.IsAllowed)
        {
            _log.LogInformation("Grant rədd: reason={Code}, msg={Msg}", decision.ReasonCode, decision.Message);
            throw new InvalidOperationException("Grant rədd edildi (PermissionGuard).");
        }

        // Insert-in özündə tenant filter tətbiq etmək üçün yalnız hədəf employees-də tenant-a
        // aid olduqda INSERT edilir (WHERE EXISTS). Root scope halında (@tenantId NULL) hər
        // hansı tenant üzvünə override yazıla bilər — vendor administrasiyası üçün.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.user_permission_overrides (user_id, flag_key, granted, granted_by, granted_at)
              SELECT @u, @k, TRUE, @by, NOW()
              WHERE @tenantId::uuid IS NULL
                 OR EXISTS (SELECT 1 FROM kompasos.employees e
                            WHERE e.id = @u AND e.tenant_id = @tenantId)
              ON CONFLICT (user_id, flag_key) DO UPDATE SET granted = TRUE, granted_by = @by, granted_at = NOW()",
            session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = targetId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = actorId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException("Hədəf istifadəçi çağıran scope-un tenant-ına aid deyil — grant rədd edildi (SEC-008 fail-closed).");
        _log.LogInformation("Permission {Key} → user {User} verildi (by {Actor}, tenant={Tenant})",
            permissionKey, targetId, actorId, tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());
    }

    // ─────────────────────────── Revoke ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
        RevokePermissionAsync(TenantScope.Root, actorId, targetId, permissionKey, cancellationToken);

    public async Task RevokePermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(session.Connection, tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
        if (actor is null || target is null) return;
        if (!RoleGuard.CanActOn(actor.Value, target.Value))
        {
            _log.LogWarning("Revoke rədd: aktor hədəfdən yuxarı pillədə deyil.");
            return;
        }

        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.user_permission_overrides upo
              SET granted = FALSE, granted_by = @by, granted_at = NOW()
              WHERE upo.user_id = @u AND upo.flag_key = @k
                AND (@tenantId::uuid IS NULL
                     OR EXISTS (SELECT 1 FROM kompasos.employees e
                                WHERE e.id = upo.user_id AND e.tenant_id = @tenantId))",
            session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = targetId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = actorId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _log.LogInformation("Permission {Key} → user {User} geri alındı (by {Actor}, tenant={Tenant})",
            permissionKey, targetId, actorId, tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());
    }

    // ─────────────────────────── Role reads ─────────────────────────── //

    private async Task<(SystemRole? actor, SystemRole? target)> GetRolesAsync(TenantScope tenantScope, Guid actorId, Guid targetId, CancellationToken cancellationToken)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return (null, null);
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        return await ReadRolesAsync(session.Connection, tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(SystemRole? actor, SystemRole? target)> ReadRolesAsync(NpgsqlConnection conn, TenantScope tenantScope, Guid actorId, Guid targetId, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, role FROM kompasos.employees
              WHERE id = ANY(@ids)
                AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", conn);
        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = new[] { actorId, targetId };
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        SystemRole? actor = null, target = null;
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = r.GetGuid(0);
            // role NULL olduqda ParseRole NRE atardı — sxema-adaptive layihədə DB constraint zəmanətli deyil.
            var role = r.IsDBNull(1) ? (SystemRole?)null : ParseRole(r.GetString(1));
            if (id == actorId) actor = role;
            if (id == targetId) target = role;
        }
        return (actor, target);
    }

    private static SystemRole? ParseRole(string dbRole) => dbRole?.ToUpperInvariant() switch
    {
        "ROOT" => SystemRole.Root,
        "CEO" => SystemRole.Ceo,
        "ADMIN" => SystemRole.Admin,
        "HR_ADMIN" => SystemRole.HrAdmin,
        "STORE_MANAGER" => SystemRole.StoreManager,
        "CAMERA_OPERATOR" => SystemRole.CameraOperator,
        "SELLER" => SystemRole.Seller,
        _ => null
    };
}

public static class DsnConverter
{
    public static string ToNpgsql(string dsn)
    {
        if (dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(dsn);
            var b = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Database = uri.AbsolutePath.TrimStart('/'),
                SslMode = SslMode.Require
            };
            var parts = uri.UserInfo.Split(':', 2);
            b.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) b.Password = Uri.UnescapeDataString(parts[1]);
            return b.ConnectionString;
        }

        // PENTEST FIX H-1: key/value formasında verilən DSN-ə də SSL mode Require
        // məcburi edirik. Əvvəlki impl DSN-i olduğu kimi qaytarırdı — operator SslMode=Disable
        // yazsa, TLS-siz açıq trafik keçərdi (kompromis olunmuş şəbəkədə credential leak).
        // Explicit SslMode Prefer/Require/VerifyCA/VerifyFull qalır, əks halda Require zorlanır.
        try
        {
            var b = new NpgsqlConnectionStringBuilder(dsn);
            if (b.SslMode is SslMode.Disable or SslMode.Allow)
                b.SslMode = SslMode.Require;
            return b.ConnectionString;
        }
        catch
        {
            // Parse edilə bilməyən DSN-i toxunmayaq — caller-ə error qayıtsın.
            return dsn;
        }
    }
}
