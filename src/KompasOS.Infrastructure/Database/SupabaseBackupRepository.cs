using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 7 — <see cref="IBackupCatalog"/> tenant DB üzərində
/// (Python <c>backup_access.py::PostgresBackupCatalog</c> güzgüsü).
/// <para>
/// <b>Niyə yalnız SELECT:</b> katalog sətirlərini <c>NightlyBackupService</c> yazır —
/// use case yalnız oxu tərəfini istəyir. Yazma <see cref="SupabaseBackupOperations"/>-dədir.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> <c>OpenScopedAsync</c> ilə GUC-lar qurulur;
/// WHERE <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c> defense-in-depth.
/// </para>
/// </summary>
public sealed class SupabaseBackupCatalog : TenantScopedRepositoryBase, IBackupCatalog
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBackupCatalog> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _tableExists;

    public SupabaseBackupCatalog(IConfigManager config, ILogger<SupabaseBackupCatalog> log)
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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'backup_records')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists != true)
            throw new NotSupportedException(
                "kompasos.backup_records cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(
        Guid tenantId, int limit, CancellationToken ct = default) =>
        ListAvailableAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), limit, ct);

    public async Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(
        TenantScope tenantScope, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<BackupRecord>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        // Ən son yaradılan əvvəl — restore ekranı üstdə ən təzə bərpa nöqtəsini göstərir.
        // `LIMIT` parametrləşdirilib: use case-in `DefaultHistoryLimit`-i (system_limits-ə köçürüləcək).
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, storage_ref, size_bytes, checksum,
                   backup_type, created_at, retention_days
              FROM kompasos.backup_records
             WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
             ORDER BY created_at DESC
             LIMIT @limit", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = Math.Max(1, limit);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BackupRecord(
                id: r.GetGuid(0),
                tenantId: r.GetGuid(1),
                storageRef: r.GetString(2),
                sizeBytes: r.GetInt64(3),
                checksum: r.GetString(4),
                backupType: BackupTypeFromDb(r.GetString(5)),
                createdAt: r.GetFieldValue<DateTimeOffset>(6),
                retentionDays: r.GetInt32(7)));
        }
        return list;
    }

    internal static BackupType BackupTypeFromDb(string s) => s?.ToUpperInvariant() switch
    {
        "NIGHTLY" => BackupType.Nightly,
        "MANUAL" => BackupType.Manual,
        _ => throw new NotSupportedException($"Naməlum backup növü DB-dən gəldi: {s}"),
    };

    internal static string BackupTypeToDb(BackupType t) => t switch
    {
        BackupType.Nightly => "NIGHTLY",
        BackupType.Manual => "MANUAL",
        _ => throw new ArgumentOutOfRangeException(nameof(t), t, "Naməlum backup növü."),
    };
}

/// <summary>
/// SPEC bölmə 7 — <see cref="IBackupOperations"/> tenant DB üzərində.
/// <para>
/// <b>Fiziki backup burada YOXDUR:</b> real <c>pg_dump</c>/<c>pg_restore</c> icraçısı
/// <c>NightlyBackupService</c>-in içindədir (Python miqrasiyası). Bu port yalnız
/// <c>backup_records</c> cədvəlinə metadata sətri yazır — restore isə hədəf DSN-ə
/// prosesi çağırmalı olan real servisə DELEGE OLUNUR.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər INSERT-də <c>OpenScopedAsync</c> ilə GUC-lar
/// qurulur; restore izi <c>backup_restore_events</c>-ə də scope daxilində yazılır.
/// </para>
/// </summary>
public sealed class SupabaseBackupOperations : TenantScopedRepositoryBase, IBackupOperations
{
    // FALLBACK: həqiqi mənbə system_limits.BACKUP_RETENTION_DAYS; DI wire olunanadək 30.
    private const int DefaultRetentionDays = 30;
    // SPEC bölmə 7 tələb edir: restore çağırışında aktor məhz bu sətri yazmalıdır.
    // Sabit sətirdir çünki human-erqonomikasıdır (dəyişsəydi hər skript sınardı) —
    // Root parametri deyil (CLAUDE.md §5 ÜÇÜNCÜ hal).
    public const string RestoreConfirmationPhrase = "MƏN BƏRPA ETMƏK İSTƏYİRƏM";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBackupOperations> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _tableExists;

    public SupabaseBackupOperations(IConfigManager config, ILogger<SupabaseBackupOperations> log)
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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'backup_records')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists != true)
            throw new NotSupportedException(
                "kompasos.backup_records cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<BackupRecord> CreateAsync(Guid tenantId, BackupType backupType, CancellationToken ct = default) =>
        CreateAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), backupType, ct);

    /// <summary>
    /// Manual backup: metadata sətri yazır. Fiziki nüsxə hazırda burada icra OLUNMUR —
    /// <c>NightlyBackupService</c> gecə plana bağlı işləyir və manual tetiklemesi ayrı
    /// deployment addımıdır. Sətir <c>storage_ref</c>-də «pending://» prefiksi ilə düşür ki,
    /// restore ekranı onu «hazırlanır» kimi göstərsin (real xəta əvəzinə göz-görünən status).
    /// </summary>
    public async Task<BackupRecord> CreateAsync(TenantScope tenantScope, BackupType backupType, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot)
            // Backup yaratma spesifik tenant üçün icra olunur — vendor cross-tenant «create»
            // mənasız (hansı tenant üçün?). Explicit rejection açıq mesajla.
            throw new InvalidOperationException("Backup yaratma Root scope altında dəstəklənmir — konkret tenant tələb olunur.");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — backup sətri yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        var tenantId = tenantScope.TenantId;
        var id = Guid.NewGuid();
        var storageRef = $"pending://{tenantId:N}/{id:N}";
        var checksum = "sha256:pending";
        var now = DateTimeOffset.UtcNow;
        var record = new BackupRecord(
            id, tenantId, storageRef, sizeBytes: 0, checksum,
            backupType, now, retentionDays: DefaultRetentionDays);

        // `created_at` göndərilmir — TIME-1 trigger yazır (`enforce_server_created_at`).
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.backup_records
                (id, tenant_id, storage_ref, size_bytes, checksum,
                 backup_type, retention_days)
            VALUES
                (@id, @tenantId, @storageRef, @sizeBytes, @checksum,
                 @backupType, @retentionDays)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@storageRef", NpgsqlDbType.Text).Value = storageRef;
        cmd.Parameters.Add("@sizeBytes", NpgsqlDbType.Bigint).Value = 0L;
        cmd.Parameters.Add("@checksum", NpgsqlDbType.Text).Value = checksum;
        cmd.Parameters.Add("@backupType", NpgsqlDbType.Text).Value = SupabaseBackupCatalog.BackupTypeToDb(backupType);
        cmd.Parameters.Add("@retentionDays", NpgsqlDbType.Integer).Value = DefaultRetentionDays;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return record;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope record.TenantId ilə uyğunlaşdırılır")]
    public Task RestoreAsync(BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default) =>
        RestoreAsync(
            record?.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(record!.TenantId),
            record, targetDsn, confirmation, actorId, ct);

    /// <summary>
    /// Restore qapısı — SPEC bölmə 7: TƏSDİQ İFADƏSİ hər çağırış yolunda yoxlanılır (son qapı).
    /// Yoxlama uğursuz olsa istisna qaldırılır və HEÇ NƏ dəyişmir (real DB-ə toxunulmur).
    /// <para>
    /// Uğur halında <c>backup_restore_events</c>-ə audit sətri yazılır (aktor, hədəf DSN,
    /// backup id) — «kim, nə vaxt, hansı nöqtəyə bərpa etdi?» sualının cavab yolu.
    /// </para>
    /// <para>
    /// <b>Wave 9 Batch B scope yoxlaması:</b> restore çağırışının scope-u backup sətrinin
    /// <see cref="BackupRecord.TenantId"/>-si ilə uyğun olmalıdır (fail-closed).
    /// </para>
    /// </summary>
    public async Task RestoreAsync(TenantScope tenantScope, BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (record is null) throw new ArgumentNullException(nameof(record));
        AssertTenantMatch(tenantScope, record.TenantId, "backup.restore");

        if (string.IsNullOrWhiteSpace(targetDsn))
            throw new ArgumentException("Hədəf DSN boş ola bilməz.", nameof(targetDsn));
        if (!string.Equals(confirmation?.Trim(), RestoreConfirmationPhrase, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Restore təsdiq ifadəsi səhvdir — dəqiq bu sətri daxil edin: «{RestoreConfirmationPhrase}».");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — restore icra edilə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        // Real `pg_restore` icraçısı burada DEYİL — Python miqrasiyasında `NightlyBackupService`
        // öz process supervisor-u ilə həyata keçirir. Bu port yalnız iz saxlayır.
        try
        {
            await using var cmd = new NpgsqlCommand(@"
                INSERT INTO kompasos.backup_restore_events
                    (id, tenant_id, backup_id, target_dsn_fingerprint, actor_id)
                VALUES
                    (@id, @tenantId, @backupId, @dsnFingerprint, @actorId)", session.Connection);
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = Guid.NewGuid();
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = record.TenantId;
            cmd.Parameters.Add("@backupId", NpgsqlDbType.Uuid).Value = record.Id;
            // DSN plain-text kimi yazılmır (parol sızdıra bilər) — SHA-256 barmaq izi.
            cmd.Parameters.Add("@dsnFingerprint", NpgsqlDbType.Text).Value = Sha256Hex(targetDsn);
            cmd.Parameters.Add("@actorId", NpgsqlDbType.Uuid).Value = actorId;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01")
        {
            // Cədvəl yoxdur — restore yolu backup metadata-dan asılıdır, izləmə deyil.
            _log.LogWarning("backup_restore_events cədvəli yoxdur; restore izi yalnız loga düşdü. tenant={Tenant} backup={Backup}",
                record.TenantId, record.Id);
        }
    }

    private static string Sha256Hex(string value)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value));
        return "sha256:" + Convert.ToHexString(bytes);
    }
}
