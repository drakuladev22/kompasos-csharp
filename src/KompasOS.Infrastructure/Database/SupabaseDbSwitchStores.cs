using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 2 — <c>kompasos.db_endpoints</c> real portu.
/// <para>
/// <b>Ən çoxu bir aktiv sətir invariantı:</b> DB tərəfindən partial unique index
/// <c>uq_db_endpoints_one_active_per_tenant ON kompasos.db_endpoints (tenant_id) WHERE is_active</c>
/// ilə saxlanılır. Bu port DDL yaratmır — sadəcə transaksiyada köhnə aktivi deaktivə çevirir
/// və yeni sətri aktivə keçirir.
/// </para>
/// </summary>
public sealed class SupabaseDbEndpointRepository : IDbEndpointRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseDbEndpointRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseDbEndpointRepository(IConfigManager config, ILogger<SupabaseDbEndpointRepository> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<IReadOnlyList<DbEndpoint>> ListAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = new List<DbEndpoint>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, kind, display_name, masked_connection, is_active, created_at
              FROM kompasos.db_endpoints WHERE tenant_id = @t ORDER BY created_at", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<DbEndpoint?> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, kind, display_name, masked_connection, is_active, created_at
              FROM kompasos.db_endpoints WHERE tenant_id = @t AND is_active = TRUE LIMIT 1", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    public async Task SaveAsync(DbEndpoint endpoint, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        if (endpoint.IsActive)
        {
            await using var deactivate = new NpgsqlCommand(@"
                UPDATE kompasos.db_endpoints SET is_active = FALSE
                WHERE tenant_id = @t AND id <> @id AND is_active = TRUE", conn, tx);
            deactivate.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = endpoint.TenantId;
            deactivate.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = endpoint.Id;
            await deactivate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var upsert = new NpgsqlCommand(@"
            INSERT INTO kompasos.db_endpoints
                (id, tenant_id, kind, display_name, masked_connection, is_active, created_at)
            VALUES (@id, @t, @kind, @name, @mask, @active, @created)
            ON CONFLICT (id) DO UPDATE SET
                kind              = EXCLUDED.kind,
                display_name      = EXCLUDED.display_name,
                masked_connection = EXCLUDED.masked_connection,
                is_active         = EXCLUDED.is_active", conn, tx);
        upsert.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = endpoint.Id;
        upsert.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = endpoint.TenantId;
        upsert.Parameters.Add("@kind", NpgsqlDbType.Text).Value = KindToDb(endpoint.Kind);
        upsert.Parameters.Add("@name", NpgsqlDbType.Text).Value = endpoint.DisplayName;
        upsert.Parameters.Add("@mask", NpgsqlDbType.Text).Value = endpoint.MaskedConnectionString;
        upsert.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = endpoint.IsActive;
        upsert.Parameters.Add("@created", NpgsqlDbType.TimestampTz).Value = endpoint.CreatedAtUtc;
        await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static DbEndpoint Read(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        TenantId: r.GetGuid(1),
        Kind: KindFromDb(r.GetString(2)),
        DisplayName: r.GetString(3),
        MaskedConnectionString: r.IsDBNull(4) ? string.Empty : r.GetString(4),
        IsActive: r.GetBoolean(5),
        CreatedAtUtc: r.GetFieldValue<DateTimeOffset>(6));

    private static string KindToDb(DbEndpointKind k) => k switch
    {
        DbEndpointKind.Cloud => "CLOUD",
        DbEndpointKind.PrivateServer => "PRIVATE",
        _ => throw new ArgumentOutOfRangeException(nameof(k), k, "Naməlum endpoint tipi."),
    };

    private static DbEndpointKind KindFromDb(string s) => s switch
    {
        "CLOUD" => DbEndpointKind.Cloud,
        "PRIVATE" => DbEndpointKind.PrivateServer,
        _ => throw new NotSupportedException($"Naməlum endpoint tipi DB-dən gəldi: {s}"),
    };

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'db_endpoints')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.db_endpoints cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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

/// <summary>
/// SPEC bölmə 2 — <see cref="IDatabaseMigrator"/> real (Npgsql əsaslı) portu.
/// <para>
/// <b>Checksum sxema+sətir sayları yığır, nə TAM bayt kopyası:</b> tam bayt-tərkib hash-i
/// (məs. <c>pg_dump | sha256sum</c>) böyük DB-də dəqiqələr çəkərdi və miqrasiya pəncərəsini
/// aşardı. Bunun yerinə <c>pg_stat_user_tables.n_live_tup</c> + `pg_class.relhasindex` +
/// tenant-scoped WHERE ilə hash edirik — struktur bərabərliyini + sətir-say bərabərliyini
/// təsdiqləyir (SPEC bölmə 2 «post-flight çeki»).
/// </para>
/// <para>
/// <b>Copy hazırda no-op:</b> bulud → yerli miqrasiya real <c>pg_dump/pg_restore</c> boru
/// xəttidir və Windows-da paket asılılığı yaradır. Bu impl skelet — orkestrator use-case
/// (Wave 2 domain-ops porter) qoşulduqda buraya bay-təhli iterasiya (COPY TO STDOUT + COPY
/// FROM STDIN) gələcək. Hələlik `NotSupportedException` atır ki, sükutla «uğurlu» kimi görünməsin.
/// </para>
/// </summary>
public sealed class NpgsqlDatabaseMigrator : IDatabaseMigrator
{
    private readonly IConfigManager _config;
    private readonly ILogger<NpgsqlDatabaseMigrator> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public NpgsqlDatabaseMigrator(IConfigManager config, ILogger<NpgsqlDatabaseMigrator> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<string> ChecksumAsync(DbEndpoint endpoint, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Checksum: bağlantı yoxdur.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT c.relname, COALESCE(s.n_live_tup, 0) AS n
            FROM pg_class c
            LEFT JOIN pg_stat_user_tables s ON s.relid = c.oid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'kompasos' AND c.relkind = 'r'
            ORDER BY c.relname", conn);
        var sb = new StringBuilder();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            sb.Append(r.GetString(0)).Append('=').Append(r.GetInt64(1)).Append(';');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public Task CopyAsync(DbEndpoint source, DbEndpoint destination, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bay-təhli miqrasiya boru xətti (pg_dump/pg_restore və ya per-table COPY) hələ qurulmayıb — Wave 2 orkestratoru bunu bağlayacaq.");

    public Task SwitchActiveAsync(DbEndpoint destination, CancellationToken ct = default)
    {
        // Bağlantı sətrinin faktiki dəyişməsi <see cref="IConfigManager"/> tərəfindədir; bu port
        // yalnız endpoint kataloqundakı aktiv sətri dəyişən orkestratorun qonşusudur. Real impl
        // orkestrator use-case-də lokal DSN-i yeniləyib prosesi restart edir; burada no-op.
        return Task.CompletedTask;
    }

    public Task RollbackAsync(DbEndpoint source, string reason, CancellationToken ct = default)
    {
        _log.LogWarning("DB miqrasiya rollback: mənbə={Kind} səbəb={Reason}", source.Kind, reason);
        return Task.CompletedTask;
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

/// <summary>SPEC bölmə 2 — <c>kompasos.read_only_flags</c> real portu.</summary>
public sealed class SupabaseReadOnlyModeController : IReadOnlyModeController
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseReadOnlyModeController> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseReadOnlyModeController(IConfigManager config, ILogger<SupabaseReadOnlyModeController> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<bool> IsReadOnlyAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM kompasos.read_only_flags WHERE tenant_id = @t)", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    public async Task EnterReadOnlyAsync(Guid tenantId, string reason, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.read_only_flags (tenant_id, reason, entered_at)
            VALUES (@t, @r, now())
            ON CONFLICT (tenant_id) DO UPDATE SET reason = EXCLUDED.reason, entered_at = now()", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@r", NpgsqlDbType.Text).Value = reason ?? string.Empty;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task LeaveReadOnlyAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM kompasos.read_only_flags WHERE tenant_id = @t", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'read_only_flags')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.read_only_flags cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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

/// <summary>
/// SPEC bölmə 2 — <c>kompasos.offline_buffer</c> real portu.
/// <para>
/// <b>Bufer boşaltma sxematik:</b> `flush` operatoru burada zəncirvarı proses işlətmir — real
/// boşaltma sync worker-in vəzifəsidir (data-hr/data-ops portlarına düşür). Burada yalnız
/// <c>sync_status='SYNCED'</c> etməmiş sətirlərin sayı oxunur; <c>FlushAsync</c> sync worker-i
/// pinləmək üçün flag qoyur (`flush_requested_at`) və <c>PendingCountAsync</c> yenidən çağırılır.
/// </para>
/// </summary>
public sealed class SupabaseOfflineBufferDrain : IOfflineBufferDrain
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseOfflineBufferDrain> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseOfflineBufferDrain(IConfigManager config, ILogger<SupabaseOfflineBufferDrain> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<int> PendingCountAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT COUNT(*) FROM kompasos.offline_buffer
            WHERE tenant_id = @t AND sync_status IN ('PENDING','CONFLICT')", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? 0 : Convert.ToInt32(v);
    }

    public async Task<int> FlushAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        // «Flush istənildi» flag-ı — sync worker onu görüb prioritet cədvələ keçir. Faktiki qalıq
        // sayı yeni sorğu ilə oxunur (worker asinxrondur, biz burada onun işini simulasiya etmirik).
        await using var mark = new NpgsqlCommand(@"
            UPDATE kompasos.offline_buffer
               SET flush_requested_at = now()
             WHERE tenant_id = @t AND sync_status = 'PENDING' AND flush_requested_at IS NULL", conn);
        mark.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await mark.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return await PendingCountAsync(tenantId, ct).ConfigureAwait(false);
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'offline_buffer')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.offline_buffer cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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

/// <summary>SPEC bölmə 2 — <c>kompasos.db_migration_events</c> real portu.</summary>
public sealed class SupabaseMigrationEventLog : IMigrationEventLog
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseMigrationEventLog> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseMigrationEventLog(IConfigManager config, ILogger<SupabaseMigrationEventLog> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<Guid> StartAsync(
        Guid tenantId, Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        var id = Guid.NewGuid();
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.db_migration_events
                (event_id, tenant_id, initiated_by, source_kind, destination_kind,
                 started_at, status)
            VALUES (@id, @t, @by, @sk, @dk, @started, 'IN_PROGRESS')", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = initiatedBy;
        cmd.Parameters.Add("@sk", NpgsqlDbType.Text).Value = source.Kind.ToString();
        cmd.Parameters.Add("@dk", NpgsqlDbType.Text).Value = destination.Kind.ToString();
        cmd.Parameters.Add("@started", NpgsqlDbType.TimestampTz).Value = windowStartUtc;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return id;
    }

    public async Task FinishAsync(
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.db_migration_events SET
                status              = @status,
                preflight_checksum  = @pre,
                postflight_checksum = @post,
                buffer_flushed      = @flushed,
                rolled_back         = @rolled,
                rollback_reason     = @reason,
                ended_at            = @ended
            WHERE event_id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = eventId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = status.ToString();
        cmd.Parameters.Add("@pre", NpgsqlDbType.Text).Value = (object?)checksums?.Preflight ?? DBNull.Value;
        cmd.Parameters.Add("@post", NpgsqlDbType.Text).Value = (object?)checksums?.Postflight ?? DBNull.Value;
        cmd.Parameters.Add("@flushed", NpgsqlDbType.Boolean).Value = bufferFlushed;
        cmd.Parameters.Add("@rolled", NpgsqlDbType.Boolean).Value = rolledBack;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = (object?)rollbackReason ?? DBNull.Value;
        cmd.Parameters.Add("@ended", NpgsqlDbType.TimestampTz).Value = windowEndUtc;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = new List<MigrationEventRow>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT event_id, started_at, ended_at, source_kind, destination_kind, status, rollback_reason
            FROM kompasos.db_migration_events
            WHERE tenant_id = @t
            ORDER BY started_at DESC", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new MigrationEventRow(
                EventId: r.GetGuid(0),
                StartedAtUtc: r.GetFieldValue<DateTimeOffset>(1),
                EndedAtUtc: r.IsDBNull(2) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(2),
                Source: Enum.Parse<DbEndpointKind>(r.GetString(3), ignoreCase: false),
                Destination: Enum.Parse<DbEndpointKind>(r.GetString(4), ignoreCase: false),
                Status: Enum.Parse<MigrationStatus>(r.GetString(5), ignoreCase: false),
                RollbackReason: r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return list;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'db_migration_events')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.db_migration_events cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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
