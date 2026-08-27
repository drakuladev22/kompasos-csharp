using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 2 — <see cref="IPermissionService"/> tenant DB üzərində.
/// <list type="bullet">
/// <item>Cari icazəni <c>kompasos.v_effective_permissions</c> view-dan oxuyur (defolt + override).</item>
/// <item>Vermə/geri alma <see cref="PermissionGuard"/> ilə local yoxlanılır, sonra DB-yə yazılır;
///   DB tərəfindəki <c>enforce_permission_hardlock()</c> trigger-i əlavə müdafiə xəttidir.</item>
/// </list>
/// </summary>
public sealed class SupabasePermissionService : IPermissionService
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

    public async Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM kompasos.v_effective_permissions WHERE user_id = @u AND flag_key = @k AND granted = TRUE)",
            conn);
        cmd.Parameters.AddWithValue("@u", userId);
        cmd.Parameters.AddWithValue("@k", permissionKey);
        var r = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return r is bool b && b;
    }

    public async Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        var (actor, target) = await GetRolesAsync(actorId, targetId, cancellationToken).ConfigureAwait(false);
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

    public async Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        // PERF: əvvəllər CanGrantAsync ayrıca bağlantı açır, sonra INSERT üçün başqa bağlantı açılırdı.
        // İndi tək bağlantı üzərində rol oxu + INSERT edilir — DB round-trip yarıya endi.
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Config yoxdur — grant edilə bilməz.");
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(conn, actorId, targetId, cancellationToken).ConfigureAwait(false);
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

        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.user_permission_overrides (user_id, flag_key, granted, granted_by, granted_at)
              VALUES (@u, @k, TRUE, @by, NOW())
              ON CONFLICT (user_id, flag_key) DO UPDATE SET granted = TRUE, granted_by = @by, granted_at = NOW()",
            conn);
        cmd.Parameters.AddWithValue("@u", targetId);
        cmd.Parameters.AddWithValue("@k", permissionKey);
        cmd.Parameters.AddWithValue("@by", actorId);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _log.LogInformation("Permission {Key} → user {User} verildi (by {Actor})", permissionKey, targetId, actorId);
    }

    public async Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        // PERF: tək bağlantı — rol oxu + UPDATE (əvvəllər 2 conn open).
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(conn, actorId, targetId, cancellationToken).ConfigureAwait(false);
        if (actor is null || target is null) return;
        if (!RoleGuard.CanActOn(actor.Value, target.Value))
        {
            _log.LogWarning("Revoke rədd: aktor hədəfdən yuxarı pillədə deyil.");
            return;
        }

        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.user_permission_overrides SET granted = FALSE, granted_by = @by, granted_at = NOW()
              WHERE user_id = @u AND flag_key = @k",
            conn);
        cmd.Parameters.AddWithValue("@u", targetId);
        cmd.Parameters.AddWithValue("@k", permissionKey);
        cmd.Parameters.AddWithValue("@by", actorId);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _log.LogInformation("Permission {Key} → user {User} geri alındı (by {Actor})", permissionKey, targetId, actorId);
    }

    private async Task<(SystemRole? actor, SystemRole? target)> GetRolesAsync(Guid actorId, Guid targetId, CancellationToken cancellationToken)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return (null, null);
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ReadRolesAsync(conn, actorId, targetId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(SystemRole? actor, SystemRole? target)> ReadRolesAsync(NpgsqlConnection conn, Guid actorId, Guid targetId, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT id, role FROM kompasos.employees WHERE id = ANY(@ids)", conn);
        cmd.Parameters.AddWithValue("@ids", new[] { actorId, targetId });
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

internal static class DsnConverter
{
    public static string ToNpgsql(string dsn)
    {
        if (!dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)) return dsn;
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
}
