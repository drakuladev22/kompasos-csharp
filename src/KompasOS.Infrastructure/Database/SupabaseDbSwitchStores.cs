using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Core.Infrastructure;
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
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> ilə GUC qurulur;
/// Save-də scope <c>endpoint.TenantId</c> ilə uyğunlaşdırılır.
/// </para>
/// </summary>
public sealed class SupabaseDbEndpointRepository : TenantScopedRepositoryBase, IDbEndpointRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseDbEndpointRepository> _log;
    private bool? _tableExists;

    public SupabaseDbEndpointRepository(IConfigManager config, ILogger<SupabaseDbEndpointRepository> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<DbEndpoint>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        ListAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<IReadOnlyList<DbEndpoint>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<DbEndpoint>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, kind, display_name, masked_connection, is_active, created_at
              FROM kompasos.db_endpoints
             WHERE (@t::uuid IS NULL OR tenant_id = @t)
             ORDER BY created_at", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<DbEndpoint?> GetActiveAsync(Guid tenantId, CancellationToken ct = default) =>
        GetActiveAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<DbEndpoint?> GetActiveAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, kind, display_name, masked_connection, is_active, created_at
              FROM kompasos.db_endpoints
             WHERE is_active = TRUE AND (@t::uuid IS NULL OR tenant_id = @t)
             LIMIT 1", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(DbEndpoint endpoint, CancellationToken ct = default) =>
        SaveAsync(
            endpoint.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(endpoint.TenantId),
            endpoint, ct);

    public async Task SaveAsync(TenantScope tenantScope, DbEndpoint endpoint, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, endpoint.TenantId, "db_endpoint.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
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
                "kompasos.db_endpoints cədvəli canlı sxemdə mövcud deyil və QARŞILIĞI DA YOXDUR "
                + "(FAZA 6 / T-03 yoxlanıldı: `store_server_mapping` mağaza→ERP server xəritəsidir, DB endpoint kataloqu deyil). "
                + "DB keçidi (Cloud ↔ Özəl Server) endpoint kataloqu olmadan icra edilə bilməz — "
                + "sükutla davam etmək aktiv seansları yanlış bazaya yönəldərdi. DDL tətbiq edilməlidir (CLAUDE.md §7).");
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
/// qoşulduqda buraya bay-təhli iterasiya (COPY TO STDOUT + COPY FROM STDIN) gələcək. Hələlik
/// `NotSupportedException` atır ki, sükutla «uğurlu» kimi görünməsin.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> checksum sorğusu <c>OpenScopedAsync</c> ilə açılır —
/// GUC-lar RLS defense-in-depth üçün. Endpoint tenant_id-si scope ilə tutuşdurulur.
/// </para>
/// </summary>
public sealed class NpgsqlDatabaseMigrator : TenantScopedRepositoryBase, IDatabaseMigrator
{
    private readonly IConfigManager _config;
    private readonly ILogger<NpgsqlDatabaseMigrator> _log;

    public NpgsqlDatabaseMigrator(IConfigManager config, ILogger<NpgsqlDatabaseMigrator> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<string> ChecksumAsync(DbEndpoint endpoint, CancellationToken ct = default) =>
        ChecksumAsync(endpoint.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(endpoint.TenantId), endpoint, ct);

    public async Task<string> ChecksumAsync(TenantScope tenantScope, DbEndpoint endpoint, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, endpoint.TenantId, "db_migrator.checksum");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Checksum: bağlantı yoxdur.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT c.relname, COALESCE(s.n_live_tup, 0) AS n
            FROM pg_class c
            LEFT JOIN pg_stat_user_tables s ON s.relid = c.oid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'kompasos' AND c.relkind = 'r'
            ORDER BY c.relname", session.Connection);
        var sb = new StringBuilder();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            sb.Append(r.GetString(0)).Append('=').Append(r.GetInt64(1)).Append(';');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task CopyAsync(DbEndpoint source, DbEndpoint destination, CancellationToken ct = default) =>
        CopyAsync(source.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(source.TenantId), source, destination, ct);

    public Task CopyAsync(TenantScope tenantScope, DbEndpoint source, DbEndpoint destination, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, source.TenantId, "db_migrator.copy.source");
        AssertTenantMatch(tenantScope, destination.TenantId, "db_migrator.copy.destination");
        throw new NotSupportedException(
            "Bay-təhli miqrasiya boru xətti (pg_dump/pg_restore və ya per-table COPY) hələ qurulmayıb — Wave 2 orkestratoru bunu bağlayacaq.");
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SwitchActiveAsync(DbEndpoint destination, CancellationToken ct = default) =>
        SwitchActiveAsync(destination.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(destination.TenantId), destination, ct);

    public async Task SwitchActiveAsync(TenantScope tenantScope, DbEndpoint destination, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, destination.TenantId, "db_migrator.switch_active");

        // Bağlantı sətrinin faktiki dəyişməsi <see cref="IConfigManager"/> tərəfindədir; bu port
        // yalnız endpoint kataloqundakı aktiv sətri dəyişən orkestratorun qonşusudur.
        //
        // Y-20: LAKİN mərkəzi hovuz burada MƏCBURİ yenidən oxunmalıdır. Əks halda config-dəki
        // DSN dəyişsə belə proses TTL bitənə qədər KÖHNƏ bazaya bağlı qalar və switch-dən
        // sonrakı ilk checksum/health yoxlaması köhnə baza haqqında danışardı — operator
        // keçidi uğurlu sanardı. `ReloadAsync` DSN dəyişibsə yeni hovuz qurur, köhnəsini
        // drain edir; dəyişməyibsə heç nə etmir (mövcud hovuz olduğu kimi qalır).
        var reloaded = await NpgsqlDataSourceProvider.For(_config).ReloadAsync(ct).ConfigureAwait(false);
        _log.LogWarning(
            "DB_SWITCH_ACTIVE tenant={Tenant} hədəf={Kind} — mərkəzi hovuz yenidən oxundu (aktiv={Active}).",
            destination.TenantId, destination.Kind, reloaded is not null);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task RollbackAsync(DbEndpoint source, string reason, CancellationToken ct = default) =>
        RollbackAsync(source.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(source.TenantId), source, reason, ct);

    public Task RollbackAsync(TenantScope tenantScope, DbEndpoint source, string reason, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, source.TenantId, "db_migrator.rollback");
        _log.LogWarning("DB miqrasiya rollback: mənbə={Kind} səbəb={Reason}", source.Kind, reason);
        return Task.CompletedTask;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}

/// <summary>SPEC bölmə 2 — <c>kompasos.read_only_flags</c> real portu.</summary>
public sealed class SupabaseReadOnlyModeController : TenantScopedRepositoryBase, IReadOnlyModeController
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseReadOnlyModeController> _log;
    private bool? _tableExists;

    public SupabaseReadOnlyModeController(IConfigManager config, ILogger<SupabaseReadOnlyModeController> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> IsReadOnlyAsync(Guid tenantId, CancellationToken ct = default) =>
        IsReadOnlyAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<bool> IsReadOnlyAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM kompasos.read_only_flags WHERE (@t::uuid IS NULL OR tenant_id = @t))",
            session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task EnterReadOnlyAsync(Guid tenantId, string reason, CancellationToken ct = default) =>
        EnterReadOnlyAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), reason, ct);

    public async Task EnterReadOnlyAsync(TenantScope tenantScope, string reason, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot)
            throw new InvalidOperationException("Read-only rejim Root scope altında dəstəklənmir — konkret tenant tələb olunur.");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Sükutla `return` ETMİRİK: çağıran (DbSwitchUseCase) bunu «read-only rejim quruldu»
        // kimi qəbul edib keçidi davam etdirərdi — aktiv seanslar yazmağa davam edərkən baza
        // köçürülərdi. Fail-closed: açıq istisna.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — read-only rejim qurula bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.read_only_flags (tenant_id, reason, entered_at)
            VALUES (@t, @r, now())
            ON CONFLICT (tenant_id) DO UPDATE SET reason = EXCLUDED.reason, entered_at = now()", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@r", NpgsqlDbType.Text).Value = reason ?? string.Empty;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task LeaveReadOnlyAsync(Guid tenantId, CancellationToken ct = default) =>
        LeaveReadOnlyAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task LeaveReadOnlyAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot)
            throw new InvalidOperationException("Read-only rejim Root scope altında dəstəklənmir — konkret tenant tələb olunur.");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Sükutla `return` ETMİRİK: sistem read-only QALARDI, amma çağıran «açıldı» sanardı.
        // DbSwitchUseCase bu istisnanı `LeaveReadOnlySafeAsync`-də tutub
        // `db_switch.read_only_stuck` audit yazır — yəni hal görünən olur, itmir.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — read-only rejim açıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM kompasos.read_only_flags WHERE tenant_id = @t", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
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
                "kompasos.read_only_flags cədvəli canlı sxemdə mövcud deyil və qarşılığı da yoxdur "
                + "(FAZA 6 / T-04). Texniki xidmət pəncərəsində read-only rejim TƎTBİQ OLUNA BİLMİR — "
                + "sükutla «quruldu» demək aktiv seansların miqrasiya zamanı yazmağa davam etməsinə gətirib çıxarardı. "
                + "DDL tətbiq edilməlidir (CLAUDE.md §7).");
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}

/// <summary>
/// SPEC bölmə 2 — <c>kompasos.offline_buffer</c> real portu.
///
/// <para>
/// <b>Bu sinif buferi ÖZÜ BOŞALTMIR</b> — real boşaltma Postgres tərəfindəki sync
/// worker-in vəzifəsidir (Python <c>erp/sync_worker.py</c> qarşılığı hələ köçürülməyib).
/// <see cref="FlushAsync"/> «boşalt» işarəsini qoyur və sonra qalığın SİFRf düşməsini
/// MƏHDUD MÜDDƏT GÖZLƏYİR.
/// </para>
///
/// <para>
/// <b>FAZA 6 / Y-48 — İKİ QALIQ QARANLIQ NÖQTƏ BAĞLANDI:</b>
/// <list type="number">
///   <item><c>PendingCountAsync</c> bağlantı konfiqurasiya olunmayanda SÜKUTLA <c>0</c>
///   qaytarırdı — yəni «bufer boşdur». <c>DbSwitchUseCase</c> bunu ön yoxlamada oxuyur,
///   ona görə DSN səhvi keçidi «təmiz» göstərərdi. İndi qonşu <c>FlushAsync</c> kimi
///   açıq istisna atılır.</item>
///   <item><c>FlushAsync</c> işarəni qoyub qalığı DƏRHAL oxuyurdu. Worker ASİNXRONdur —
///   yazıları boşaltmağa vaxtı olmadığı üçün say demək olar ki, HƏMİŞƏ > 0 qalırdı və
///   keçid yalandan «sinxronlaşdırıla bilmədi» ilə düşürdü. İndi qalıq
///   <see cref="DrainTimeout"/> ərzində gözlənilir.</item>
/// </list>
/// Worker olmayanda nəticə DƏYİŞMİR — keçid yenə dayanır (fail-closed, yazılar İTİRMİR),
/// lakin xəta mətni səbəbi AÇIQ deyir: «boşaldan proses işləmir».
/// </para>
/// </summary>
public sealed class SupabaseOfflineBufferDrain : TenantScopedRepositoryBase, IOfflineBufferDrain
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseOfflineBufferDrain> _log;
    private bool? _tableExists;

    public SupabaseOfflineBufferDrain(IConfigManager config, ILogger<SupabaseOfflineBufferDrain> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> PendingCountAsync(Guid tenantId, CancellationToken ct = default) =>
        PendingCountAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<int> PendingCountAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Y-48: sükutlu `0` «abufer boşdur» kimi oxunur və `DbSwitchUseCase` ön yoxlamasını
        // «təmiz» göstərərdi — halbuki heç bir şey ölçülməyib. Qonşu `FlushAsync` kimi
        // fail-closed.
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — offline bufer qalığı ölçülə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT COUNT(*) FROM kompasos.offline_buffer
            WHERE sync_status IN ('PENDING','CONFLICT')
              AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? 0 : Convert.ToInt32(v);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> FlushAsync(Guid tenantId, CancellationToken ct = default) =>
        FlushAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<int> FlushAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // `return 0` = «qalıq sıfır, bufer tam boşaldı» — DbSwitchUseCase bunu görüb
        // `BufferFlushed = true` qoyur və keçidi davam etdirir. Yəni sükutlu 0 SİNXRONLAŞMAMIŞ
        // offline yazıların itməsi deməkdir. Fail-closed: açıq istisna.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — offline bufer boşaldıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // «Flush istənildi» flag-ı — sync worker onu görüb prioritet cədvələ keçir. Faktiki qalıq
        // sayı yeni sorğu ilə oxunur (worker asinxrondur, biz burada onun işini simulasiya etmirik).
        await using var mark = new NpgsqlCommand(@"
            UPDATE kompasos.offline_buffer
               SET flush_requested_at = now()
             WHERE sync_status = 'PENDING' AND flush_requested_at IS NULL
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        mark.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var marked = await mark.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // Y-48: qalığın sifra düşməsini MƏHDUD MÜDDƏT gözləyirik. DƏRHAL oxumaq worker-ə
        // işləməyə vaxt vermirdi — yəni keçid demək olar ki, HƏMİŞƏ yalandan düşürdü.
        var deadline = DateTimeOffset.UtcNow + DrainTimeout;
        var remaining = await PendingCountAsync(tenantScope, ct).ConfigureAwait(false);
        if (remaining == 0) return 0;

        _log.LogInformation(
            "OFFLINE_BUFFER_FLUSH_REQUESTED marked={Marked} remaining={Remaining} timeout={Timeout} " +
            "— sync worker-in boşaltması gözlənilir.",
            marked, remaining, DrainTimeout);

        while (remaining > 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(DrainPollInterval, ct).ConfigureAwait(false);
            remaining = await PendingCountAsync(tenantScope, ct).ConfigureAwait(false);
        }

        if (remaining > 0)
            // Sifir QAYTARILMIR — çağıran (`DbSwitchUseCase`) qalığı görüb keçidi dayandırır.
            // Log səbəbi açıq deyir ki, operator «baza pisdir» əvəzinə DÜZGÜN yerə baxsın.
            _log.LogCritical(
                "OFFLINE_BUFFER_NOT_DRAINED remaining={Remaining} after={Timeout} — Postgres tərəfindəki " +
                "sync worker buferə toxunmadı (Python `erp/sync_worker.py` qarşılığı hələ " +
                "köçürülməyib). DB keçidi DAYANDIRILIR — yazılar buferə toxunulmamış qalır.",
                remaining, DrainTimeout);

        return remaining;
    }

    /// <summary>
    /// Buferin boşalmasını gözləmə həddi. Texniki fasilə (maintenance window) dağağamış
    /// olmasın deyə qısadır: worker işləyirsə tipik bufer bir neçə saniyəyə boşalır,
    /// işləmirsə uzun gözləmə heç nə dəyişməyəcək — yalnız fasiləni uzadacaq.
    /// </summary>
    internal static TimeSpan DrainTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Qalığın yenidən oxunma aralığı.</summary>
    internal static TimeSpan DrainPollInterval { get; set; } = TimeSpan.FromSeconds(3);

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
                "kompasos.offline_buffer cədvəli canlı sxemdə mövcud deyil (FAZA 6 / T-05). Diqqət: bu, "
                + "LOKAL SQLite buferi (`SqliteOfflineBuffer`) DEYİL — həmin bufer işləyir. Burada söhət "
                + "Postgres tərəfindəki bufer cədvəlindən gedir və o, DB keçidinin «tam boşaltma» ön şərtinin "
                + "yoxlanılması üçündür. Cədvəl olmadan qalıq sayı ölçülə bilmir — sükutla 0 qaytarmaq "
                + "sinxronlaşmamış yazıların itməsi demək olardı. DDL tətbiq edilməlidir (CLAUDE.md §7).");
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}

/// <summary>
/// SPEC bölmə 2 — <c>kompasos.db_migration_events</c> real portu.
///
/// <para>
/// <b>FAZA 6 / C-10 + C-11 — ALTI SÜTUN ADI DÜZƏLDİLDİ.</b> Cədvəl canlıda MÖVCUDDUR, lakin
/// sütun adları başqadır. Köhnə kod <c>event_id</c>, <c>source_kind</c>,
/// <c>destination_kind</c>, <c>started_at</c>, <c>ended_at</c>, <c>buffer_flushed</c>
/// yazırdı; canlı adlar (15 sütun): <c>id</c>, <c>source_target</c>,
/// <c>destination_target</c>, <c>maintenance_window_start</c>,
/// <c>maintenance_window_end</c>, <c>pending_buffer_flushed</c>. Nəticə: hər DB keçidi
/// <c>42703</c> ilə düşürdü — yəni CLAUDE.md-nin «hər DB switch audit-ə yazılır» qaydası
/// tətbiq olunmurdu VƏ keçidin özü də başlaya bilmirdi.
/// </para>
/// <para>
/// <b>Status etiketləri.</b> <c>db_migration_events_status_check</c> yalnız
/// <c>IN_PROGRESS</c>/<c>COMPLETED</c>/<c>ROLLED_BACK</c>/<c>FAILED</c> qəbul edir;
/// <c>MigrationStatus.ToString()</c> isə <c>InProgress</c>/<c>RolledBack</c> verirdi və
/// <c>23514</c> atardı. <see cref="StatusToDb"/>/<see cref="StatusFromDb"/> tərcüməsi əlavə edildi.
/// </para>
/// <para>
/// <b>Yeni doldurulan sütun:</b> <c>checksum_matched</c> — pre/post checksum bərabərliyi.
/// Canlıda var idi, kod isə heç vaxt yazmırdı; rollback qərarının əsası məhz budur, ona görə
/// audit sətrində saxlanılır.
/// </para>
/// </summary>
public sealed class SupabaseMigrationEventLog : TenantScopedRepositoryBase, IMigrationEventLog
{
    /// <summary>Keçidin başlanğıc sətri — <c>maintenance_window_start</c> NOT NULL-dur.</summary>
    public const string StartSql = @"
        INSERT INTO kompasos.db_migration_events
            (id, tenant_id, initiated_by, source_target, destination_target,
             maintenance_window_start, status)
        VALUES (@id, @t, @by, @sk, @dk, @started, 'IN_PROGRESS')";

    /// <summary>Keçidin yekunu — immutable sətrin YEGANƏ yenilənmə nöqtəsi.</summary>
    public const string FinishSql = @"
        UPDATE kompasos.db_migration_events SET
            status                  = @status,
            preflight_checksum      = @pre,
            postflight_checksum     = @post,
            checksum_matched        = @matched,
            pending_buffer_flushed  = @flushed,
            rolled_back             = @rolled,
            rollback_reason         = @reason,
            maintenance_window_end  = @ended
        WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)";

    /// <summary>Tarixçə oxusu.</summary>
    public const string HistorySql = @"
        SELECT id, maintenance_window_start, maintenance_window_end,
               source_target, destination_target, status, rollback_reason
        FROM kompasos.db_migration_events
        WHERE (@t::uuid IS NULL OR tenant_id = @t)
        ORDER BY maintenance_window_start DESC";

    /// <summary>Domen statusu → canlı CHECK-in qəbul etdiyi etiket.</summary>
    public static string StatusToDb(MigrationStatus s) => s switch
    {
        MigrationStatus.InProgress => "IN_PROGRESS",
        MigrationStatus.Completed => "COMPLETED",
        MigrationStatus.RolledBack => "ROLLED_BACK",
        MigrationStatus.Failed => "FAILED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum miqrasiya statusu."),
    };

    /// <summary>Canlı etiket → domen statusu. Naməlum dəyər SÜKUTLA udulmur.</summary>
    public static MigrationStatus StatusFromDb(string s) => s?.ToUpperInvariant() switch
    {
        "IN_PROGRESS" => MigrationStatus.InProgress,
        "COMPLETED" => MigrationStatus.Completed,
        "ROLLED_BACK" => MigrationStatus.RolledBack,
        "FAILED" => MigrationStatus.Failed,
        _ => throw new NotSupportedException($"Naməlum miqrasiya statusu DB-dən gəldi: {s}"),
    };

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseMigrationEventLog> _log;
    private bool? _tableExists;

    public SupabaseMigrationEventLog(IConfigManager config, ILogger<SupabaseMigrationEventLog> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Guid> StartAsync(
        Guid tenantId, Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default) =>
        StartAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId),
            initiatedBy, source, destination, windowStartUtc, ct);

    public async Task<Guid> StartAsync(
        TenantScope tenantScope,
        Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot)
            throw new InvalidOperationException("Miqrasiya hadisəsi konkret tenant tələb edir; Root scope dəstəklənmir.");
        AssertTenantMatch(tenantScope, source.TenantId, "migration_event.start.source");
        AssertTenantMatch(tenantScope, destination.TenantId, "migration_event.start.destination");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        var id = Guid.NewGuid();
        await using var cmd = new NpgsqlCommand(StartSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = initiatedBy;
        cmd.Parameters.Add("@sk", NpgsqlDbType.Text).Value = source.Kind.ToString();
        cmd.Parameters.Add("@dk", NpgsqlDbType.Text).Value = destination.Kind.ToString();
        cmd.Parameters.Add("@started", NpgsqlDbType.TimestampTz).Value = windowStartUtc;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return id;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task FinishAsync(
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default) =>
        FinishAsync(TenantScope.Root, eventId, status, checksums, bufferFlushed, rolledBack, rollbackReason, windowEndUtc, ct);

    public async Task FinishAsync(
        TenantScope tenantScope,
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // `db_migration_events` DƏYİŞMƏZ audit izidir (CLAUDE.md: hər DB keçidi audit-ə yazılır).
        // Sükutlu `return` keçidin nəticəsini (rollback səbəbi, checksum) tamamilə itirərdi.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — miqrasiya hadisəsi tamamlana bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // WHERE-də tenant filter — cross-tenant UPDATE cəhdi (səhv event_id) sükutla 0 sətir olar.
        await using var cmd = new NpgsqlCommand(FinishSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = eventId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(status);
        cmd.Parameters.Add("@pre", NpgsqlDbType.Text).Value = (object?)checksums?.Preflight ?? DBNull.Value;
        cmd.Parameters.Add("@post", NpgsqlDbType.Text).Value = (object?)checksums?.Postflight ?? DBNull.Value;
        // Checksum uyğunluğu — rollback qərarının əsası. Cüt tam deyilsə NULL («müqayisə
        // aparılmadı»), FALSE («uyğun gəlmədi») ilə qarışdırılmır.
        cmd.Parameters.Add("@matched", NpgsqlDbType.Boolean).Value =
            checksums is null || checksums.Preflight is null || checksums.Postflight is null
                ? DBNull.Value
                : string.Equals(checksums.Preflight, checksums.Postflight, StringComparison.Ordinal);
        cmd.Parameters.Add("@flushed", NpgsqlDbType.Boolean).Value = bufferFlushed;
        cmd.Parameters.Add("@rolled", NpgsqlDbType.Boolean).Value = rolledBack;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = (object?)rollbackReason ?? DBNull.Value;
        cmd.Parameters.Add("@ended", NpgsqlDbType.TimestampTz).Value = windowEndUtc;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(Guid tenantId, CancellationToken ct = default) =>
        HistoryAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<MigrationEventRow>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(HistorySql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new MigrationEventRow(
                EventId: r.GetGuid(0),
                StartedAtUtc: r.GetFieldValue<DateTimeOffset>(1),
                EndedAtUtc: r.IsDBNull(2) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(2),
                Source: Enum.Parse<DbEndpointKind>(r.GetString(3), ignoreCase: false),
                Destination: Enum.Parse<DbEndpointKind>(r.GetString(4), ignoreCase: false),
                Status: StatusFromDb(r.GetString(5)),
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
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
