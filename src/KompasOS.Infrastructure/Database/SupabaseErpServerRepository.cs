using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 7 — <c>kompasos.erp_servers</c> + <c>erp_server_backups</c> real port.
/// <para>
/// <b>Parol şifrələməsi (SEC-016):</b> aqreqatdan yalnız <see cref="SecretHandle"/> gəlir
/// (mask + updated_at). Real şifrəli dəyər burada yenilənmir — plain parolu use case
/// bu porta ötürmür (ExtensiveConfig-də plain qalır). SecretCipher-ın rolu: DB oxumada
/// mask-i olduğu kimi ötürmək, DB yazımında mövcud secret_encrypted-i qorumaq.
/// </para>
/// <para>
/// <b>Backup zənciri:</b> <c>erp_server_backups</c> LIFO stack — <see cref="BackupAsync(TenantScope, Guid, CancellationToken)"/>
/// hazırkı sətri kopyalayır, <see cref="RestoreLastBackupAsync(TenantScope, Guid, Guid, DateTimeOffset, CancellationToken)"/>
/// son sətri götürüb ana cədvələ yazır və backup sətrini silir.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> ilə GUC qurulur;
/// WHERE tenant_id defense-in-depth. Save-də scope <c>server.TenantId</c> ilə uyğunlaşdırılır.
/// </para>
/// </summary>
public sealed class SupabaseErpServerRepository : TenantScopedRepositoryBase, IErpServerRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseErpServerRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseErpServerRepository(IConfigManager config, ILogger<SupabaseErpServerRepository> log)
    {
        _config = config;
        _log = log;
    }

    private const string SelectColumns = @"
        SELECT id, tenant_id, server_name, connector_type, host, port, infobase, username,
               password_mask, password_updated_at,
               sync_interval_seconds, status, created_at, created_by
        FROM kompasos.erp_servers";

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<ErpServer>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        ListAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<IReadOnlyList<ErpServer>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<ErpServer>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "erp_servers", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE (@t::uuid IS NULL OR tenant_id = @t) ORDER BY created_at", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<ErpServer?> GetAsync(Guid tenantId, Guid serverId, CancellationToken ct = default) =>
        GetAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), serverId, ct);

    public async Task<ErpServer?> GetAsync(TenantScope tenantScope, Guid serverId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "erp_servers", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(ErpServer server, CancellationToken ct = default) =>
        SaveAsync(server.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(server.TenantId), server, ct);

    public async Task SaveAsync(TenantScope tenantScope, ErpServer server, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, server.TenantId, "erp_server.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTableAsync(conn, "erp_servers", ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.erp_servers
                (id, tenant_id, server_name, connector_type, host, port, infobase, username,
                 password_mask, password_updated_at,
                 sync_interval_seconds, status, created_at, created_by)
            VALUES
                (@id, @t, @name, @type, @host, @port, @info, @user,
                 @mask, @mask_at, @interval, @status, @created, @by)
            ON CONFLICT (id) DO UPDATE SET
                server_name           = EXCLUDED.server_name,
                connector_type        = EXCLUDED.connector_type,
                host                  = EXCLUDED.host,
                port                  = EXCLUDED.port,
                infobase              = EXCLUDED.infobase,
                username              = EXCLUDED.username,
                password_mask         = EXCLUDED.password_mask,
                password_updated_at   = EXCLUDED.password_updated_at,
                sync_interval_seconds = EXCLUDED.sync_interval_seconds,
                status                = EXCLUDED.status", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = server.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = server.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = server.ServerName;
        cmd.Parameters.Add("@type", NpgsqlDbType.Text).Value = ConnectorToDb(server.ConnectorType);
        cmd.Parameters.Add("@host", NpgsqlDbType.Text).Value = server.Host;
        cmd.Parameters.Add("@port", NpgsqlDbType.Integer).Value = server.Port;
        cmd.Parameters.Add("@info", NpgsqlDbType.Text).Value = server.Infobase;
        cmd.Parameters.Add("@user", NpgsqlDbType.Text).Value = server.Username;
        cmd.Parameters.Add("@mask", NpgsqlDbType.Text).Value = server.Password?.Mask ?? string.Empty;
        cmd.Parameters.Add("@mask_at", NpgsqlDbType.TimestampTz).Value =
            server.Password is null || !server.Password.IsConfigured
                ? DBNull.Value
                : (object)server.Password.UpdatedAtUtc;
        cmd.Parameters.Add("@interval", NpgsqlDbType.Integer).Value = server.SyncIntervalSeconds;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(server.Status);
        cmd.Parameters.Add("@created", NpgsqlDbType.TimestampTz).Value = server.CreatedAtUtc;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = server.CreatedBy;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task BackupAsync(Guid tenantId, Guid serverId, CancellationToken ct = default) =>
        BackupAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), serverId, ct);

    public async Task BackupAsync(TenantScope tenantScope, Guid serverId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTableAsync(conn, "erp_server_backups", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.erp_server_backups
                (backup_id, tenant_id, server_id, server_name, connector_type, host, port,
                 infobase, username, password_mask, password_updated_at,
                 sync_interval_seconds, status, created_at, created_by, archived_at)
            SELECT gen_random_uuid(), tenant_id, id, server_name, connector_type, host, port,
                   infobase, username, password_mask, password_updated_at,
                   sync_interval_seconds, status, created_at, created_by, now()
            FROM kompasos.erp_servers
             WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<ErpServer?> RestoreLastBackupAsync(
        Guid tenantId, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default) =>
        RestoreLastBackupAsync(
            tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId),
            serverId, actorId, atUtc, ct);

    public async Task<ErpServer?> RestoreLastBackupAsync(
        TenantScope tenantScope, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTableAsync(conn, "erp_server_backups", ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        Guid? backupId = null;
        ErpServer? restored = null;
        Guid resolvedTenantId = tenantScope.IsRoot ? Guid.Empty : tenantScope.TenantId;

        await using (var pick = new NpgsqlCommand(@"
            SELECT backup_id, server_name, connector_type, host, port, infobase, username,
                   password_mask, password_updated_at, sync_interval_seconds, status,
                   created_at, created_by, tenant_id
            FROM kompasos.erp_server_backups
            WHERE server_id = @id AND (@t::uuid IS NULL OR tenant_id = @t)
            ORDER BY archived_at DESC
            LIMIT 1", conn, tx))
        {
            pick.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            pick.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
            await using var r = await pick.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            backupId = r.GetGuid(0);
            var mask = r.IsDBNull(7) ? string.Empty : r.GetString(7);
            var maskAt = r.IsDBNull(8) ? DateTimeOffset.MinValue : r.GetFieldValue<DateTimeOffset>(8);
            var handle = mask.Length > 0 ? new SecretHandle(mask, maskAt) : SecretHandle.None;
            resolvedTenantId = r.GetGuid(13);
            restored = ErpServer.Hydrate(
                id: serverId,
                tenantId: resolvedTenantId,
                serverName: r.GetString(1),
                type: ConnectorFromDb(r.GetString(2)),
                host: r.GetString(3),
                port: r.GetInt32(4),
                infobase: r.GetString(5),
                username: r.GetString(6),
                password: handle,
                syncIntervalSeconds: r.GetInt32(9),
                status: StatusFromDb(r.GetString(10)),
                createdAtUtc: r.GetFieldValue<DateTimeOffset>(11),
                createdBy: r.GetGuid(12));
        }

        // Ana cədvələ yaz + backup sətrini sil (LIFO invariantı: eyni sətir təkrar bərpaya cəlb olunmasın).
        await using (var upsert = new NpgsqlCommand(@"
            UPDATE kompasos.erp_servers SET
                server_name           = @name,
                connector_type        = @type,
                host                  = @host,
                port                  = @port,
                infobase              = @info,
                username              = @user,
                password_mask         = @mask,
                password_updated_at   = @mask_at,
                sync_interval_seconds = @interval,
                status                = @status
            WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", conn, tx))
        {
            upsert.Parameters.Add("@name", NpgsqlDbType.Text).Value = restored!.ServerName;
            upsert.Parameters.Add("@type", NpgsqlDbType.Text).Value = ConnectorToDb(restored.ConnectorType);
            upsert.Parameters.Add("@host", NpgsqlDbType.Text).Value = restored.Host;
            upsert.Parameters.Add("@port", NpgsqlDbType.Integer).Value = restored.Port;
            upsert.Parameters.Add("@info", NpgsqlDbType.Text).Value = restored.Infobase;
            upsert.Parameters.Add("@user", NpgsqlDbType.Text).Value = restored.Username;
            upsert.Parameters.Add("@mask", NpgsqlDbType.Text).Value = restored.Password?.Mask ?? string.Empty;
            upsert.Parameters.Add("@mask_at", NpgsqlDbType.TimestampTz).Value =
                restored.Password is null || !restored.Password.IsConfigured
                    ? DBNull.Value
                    : (object)restored.Password.UpdatedAtUtc;
            upsert.Parameters.Add("@interval", NpgsqlDbType.Integer).Value = restored.SyncIntervalSeconds;
            upsert.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(restored.Status);
            upsert.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            upsert.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
            await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var del = new NpgsqlCommand(
            "DELETE FROM kompasos.erp_server_backups WHERE backup_id = @b", conn, tx))
        {
            del.Parameters.Add("@b", NpgsqlDbType.Uuid).Value = backupId!.Value;
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return restored;
    }

    private static ErpServer Read(NpgsqlDataReader r)
    {
        var mask = r.IsDBNull(8) ? string.Empty : r.GetString(8);
        var maskAt = r.IsDBNull(9) ? DateTimeOffset.MinValue : r.GetFieldValue<DateTimeOffset>(9);
        var handle = mask.Length > 0 ? new SecretHandle(mask, maskAt) : SecretHandle.None;
        return ErpServer.Hydrate(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            serverName: r.GetString(2),
            type: ConnectorFromDb(r.GetString(3)),
            host: r.GetString(4),
            port: r.GetInt32(5),
            infobase: r.GetString(6),
            username: r.GetString(7),
            password: handle,
            syncIntervalSeconds: r.GetInt32(10),
            status: StatusFromDb(r.GetString(11)),
            createdAtUtc: r.GetFieldValue<DateTimeOffset>(12),
            createdBy: r.GetGuid(13));
    }

    private static string ConnectorToDb(ErpConnectorType t) => t switch
    {
        ErpConnectorType.Http => "HTTP",
        ErpConnectorType.Com => "COM",
        ErpConnectorType.FileExchange => "FILE_EXCHANGE",
        _ => throw new ArgumentOutOfRangeException(nameof(t), t, "Naməlum connector tipi."),
    };

    private static ErpConnectorType ConnectorFromDb(string s) => s switch
    {
        "HTTP" => ErpConnectorType.Http,
        "COM" => ErpConnectorType.Com,
        "FILE_EXCHANGE" => ErpConnectorType.FileExchange,
        _ => throw new NotSupportedException($"Naməlum connector tipi DB-dən gəldi: {s}"),
    };

    private static string StatusToDb(ErpServerStatus s) => s switch
    {
        ErpServerStatus.Draft => "DRAFT",
        ErpServerStatus.Active => "ACTIVE",
        ErpServerStatus.Disabled => "DISABLED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum ERP statusu."),
    };

    private static ErpServerStatus StatusFromDb(string s) => s switch
    {
        "DRAFT" => ErpServerStatus.Draft,
        "ACTIVE" => ErpServerStatus.Active,
        "DISABLED" => ErpServerStatus.Disabled,
        _ => throw new NotSupportedException($"Naməlum ERP statusu DB-dən gəldi: {s}"),
    };

    private async Task EnsureTableAsync(NpgsqlConnection conn, string tableName, CancellationToken ct)
    {
        // Cari impl-də iki cədvəl var — hər ikisi ilk çağırışda yoxlanılır. Sadələşdirmə üçün flag tək
        // dəfə qoyulur (biri varsa digəri də olmalıdır — DDL vahid quraşdırmadadır).
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = @tn)", conn);
        cmd.Parameters.Add("@tn", NpgsqlDbType.Text).Value = tableName;
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (!exists)
            throw new NotSupportedException(
                $"kompasos.{tableName} cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
        _tableExists = true;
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
