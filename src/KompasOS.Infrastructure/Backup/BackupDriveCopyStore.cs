using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Backup;

/// <summary>Drive-a ikinci nüsxənin SQL-i — bax <see cref="BackupDriveCopyStore"/>.</summary>
public interface IBackupDriveCopyStore
{
    /// <returns><c>null</c> — miqrasiya 028 tətbiq olunmayıb.</returns>
    Task<BackupDriveSettingsRow?> ReadSettingsAsync(TenantScope scope, CancellationToken ct);

    /// <exception cref="BackupNotConfiguredException">Nüsxə quraşdırılmayıb.</exception>
    Task SetEnabledAsync(TenantScope scope, bool enabled, CancellationToken ct);

    Task<IReadOnlyList<BackupDriveRecordRow>> ReadRecordsAsync(TenantScope scope, IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <returns>Götürülən nüsxə; gözləyən yoxdursa və ya 028 yoxdursa <c>null</c>.</returns>
    Task<BackupDriveClaim?> TryClaimNextAsync(TenantScope scope, string machine, IReadOnlyCollection<Guid> skip, CancellationToken ct);

    Task MarkUploadedAsync(TenantScope scope, Guid recordId, string fileId, Guid connectionId, CancellationToken ct);

    Task ReleaseWithErrorAsync(TenantScope scope, Guid recordId, string error, CancellationToken ct);

    /// <summary>Götürməni səbəb YAZMADAN buraxır — «bu kompüter edə bilmir» halı (cəhd sayılmır).</summary>
    Task ReleaseAsync(TenantScope scope, Guid recordId, CancellationToken ct);

    /// <returns><c>null</c> — 028 yoxdur.</returns>
    Task<BackupDriveSummary?> ReadSummaryAsync(TenantScope scope, CancellationToken ct);

    /// <returns>Nüsxənin Drive faylı; yoxdursa (və ya 028 yoxdursa) <c>null</c>.</returns>
    Task<BackupDriveRef?> ReadDriveRefAsync(TenantScope scope, Guid recordId, CancellationToken ct);
}

public sealed record BackupDriveSettingsRow(bool Exists, bool Enabled, DateTimeOffset? Since);

public sealed record BackupDriveRecordRow(
    Guid Id, DateTimeOffset CreatedAt, string? FileId, DateTimeOffset? UploadedAt, string? LastError,
    bool Enabled, DateTimeOffset? Since);

public sealed record BackupDriveClaim(Guid RecordId, string StorageRef);

public sealed record BackupDriveSummary(
    DateTimeOffset? NewestUploadedCreatedAt, DateTimeOffset? OldestPendingCreatedAt, string? LastError);

public sealed record BackupDriveRef(string FileId, Guid? ConnectionId);

/// <summary>
/// Drive-a ikinci nüsxənin SQL anbarı (spec §5–6).
/// <para>
/// <b>Sxemə dözümlüdür:</b> 028 tətbiq olunmayan bazada sütunlar yoxdur (<c>42703</c>). Oxular
/// «miqrasiya yoxdur» mənasında <c>null</c>/boş qaytarır, istisna ATMIR — Drive hissəsi lokal
/// nüsxəni heç vaxt sındırmamalıdır. Mövcud <see cref="TenantBackupService"/> SQL-i BUNA GÖRƏ
/// dəyişdirilmir (<c>BackupDriveCopyStoreSqlTests</c>).
/// </para>
/// <para>
/// <b>Bağlantı qısa tutulur:</b> hər metod öz qısa sessiyasını açıb bağlayır — yükləmə zamanı
/// pooler-in 15 bağlantısından heç biri tutulmur (CLAUDE.md §7).
/// </para>
/// </summary>
public sealed class BackupDriveCopyStore : IBackupDriveCopyStore
{
    internal const string SelectSettingsSql = @"
        SELECT drive_copy_enabled, drive_copy_since
          FROM kompasos.backup_settings
         WHERE tenant_id = @t";

    /// <summary>
    /// Açılanda başlanğıc = o andakı ən son nüsxə (yoxdursa <c>now()</c>) — ən son nüsxə də
    /// Drive-a gedir. Artıq açıq açarı yenidən «açmaq» başlanğıcı DƏYİŞMİR.
    /// </summary>
    internal const string SetEnabledSql = @"
        UPDATE kompasos.backup_settings
           SET drive_copy_since = CASE WHEN @on AND NOT drive_copy_enabled
                                       THEN COALESCE((SELECT max(r.created_at) FROM kompasos.backup_records r
                                                       WHERE r.tenant_id = @t AND r.storage_ref NOT LIKE 'pending://%'), now())
                                       ELSE drive_copy_since END,
               drive_copy_enabled = @on,
               updated_at = now()
         WHERE tenant_id = @t";

    internal const string RecordStatesSql = @"
        SELECT r.id, r.created_at, r.drive_file_id, r.drive_uploaded_at, r.drive_last_error,
               COALESCE(s.drive_copy_enabled, false), s.drive_copy_since
          FROM kompasos.backup_records r
          LEFT JOIN kompasos.backup_settings s ON s.tenant_id = r.tenant_id
         WHERE r.tenant_id = @t AND r.id = ANY(@ids)";

    /// <summary>
    /// «Gözləyir» qaydası — <see cref="BackupDrivePolicy.StateFor"/> ilə EYNİ. Ən yeni birinci;
    /// <c>SKIP LOCKED</c> + lease: iki kompüter eyni nüsxəni götürmür; <c>@skip</c>: uğursuz nüsxə
    /// eyni turda təkrar götürülmür.
    /// </summary>
    internal const string ClaimNextSql = @"
        UPDATE kompasos.backup_records r
           SET drive_claimed_at = now(), drive_claimed_by = @machine, drive_attempts = r.drive_attempts + 1
         WHERE r.tenant_id = @t
           AND r.id = (
               SELECT c.id
                 FROM kompasos.backup_records c
                 JOIN kompasos.backup_settings s ON s.tenant_id = c.tenant_id
                WHERE c.tenant_id = @t
                  AND s.drive_copy_enabled
                  AND c.created_at >= s.drive_copy_since
                  AND c.drive_file_id IS NULL
                  AND c.storage_ref NOT LIKE 'pending://%'
                  AND NOT (c.id = ANY(@skip))
                  AND (c.drive_claimed_at IS NULL OR c.drive_claimed_at < now() - @lease)
                ORDER BY c.created_at DESC
                LIMIT 1
                FOR UPDATE OF c SKIP LOCKED)
        RETURNING r.id, r.storage_ref";

    internal const string MarkUploadedSql = @"
        UPDATE kompasos.backup_records
           SET drive_file_id = @file, drive_connection_id = @conn, drive_uploaded_at = now(),
               drive_last_error = NULL, drive_claimed_at = NULL, drive_claimed_by = NULL
         WHERE id = @id AND tenant_id = @t";

    internal const string ReleaseWithErrorSql = @"
        UPDATE kompasos.backup_records
           SET drive_last_error = @error, drive_claimed_at = NULL, drive_claimed_by = NULL
         WHERE id = @id AND tenant_id = @t AND drive_file_id IS NULL";

    /// <summary>
    /// «Bu kompüter edə bilmir» — götürmə buraxılır, <c>drive_last_error</c>-a TOXUNULMUR (başqa
    /// kompüterin yazdığı əsl səbəb qalır), götürmədə artırılan cəhd sayı geri alınır.
    /// </summary>
    internal const string ReleaseSql = @"
        UPDATE kompasos.backup_records
           SET drive_claimed_at = NULL, drive_claimed_by = NULL, drive_attempts = GREATEST(drive_attempts - 1, 0)
         WHERE id = @id AND tenant_id = @t AND drive_file_id IS NULL";

    /// <summary>
    /// Bildiriş üçün: ən yeni yüklənmiş nüsxənin anı, ən köhnə gözləyənin anı və ən yeni gözləyənin
    /// səbəbi. Qərar <see cref="BackupDrivePolicy.IsOverdue"/>-dadır.
    /// </summary>
    internal const string SummarySql = @"
        SELECT (SELECT max(u.created_at) FROM kompasos.backup_records u
                 WHERE u.tenant_id = @t AND u.drive_file_id IS NOT NULL),
               min(c.created_at),
               (array_agg(c.drive_last_error ORDER BY c.created_at DESC)
                    FILTER (WHERE c.drive_last_error IS NOT NULL))[1]
          FROM kompasos.backup_records c
          JOIN kompasos.backup_settings s ON s.tenant_id = c.tenant_id
         WHERE c.tenant_id = @t
           AND s.drive_copy_enabled
           AND c.created_at >= s.drive_copy_since
           AND c.drive_file_id IS NULL
           AND c.storage_ref NOT LIKE 'pending://%'";

    internal const string DriveRefSql = @"
        SELECT drive_file_id, drive_connection_id
          FROM kompasos.backup_records
         WHERE id = @id AND tenant_id = @t";

    private readonly IConfigManager _config;
    private readonly ILogger<BackupDriveCopyStore> _log;

    public BackupDriveCopyStore(IConfigManager config, ILogger<BackupDriveCopyStore> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<BackupDriveSettingsRow?> ReadSettingsAsync(TenantScope scope, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SelectSettingsSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return new BackupDriveSettingsRow(false, false, null);
            return new BackupDriveSettingsRow(true, r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1));
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    public async Task SetEnabledAsync(TenantScope scope, bool enabled, CancellationToken ct)
    {
        int rows;
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SetEnabledSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@on", NpgsqlDbType.Boolean).Value = enabled;
            rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            throw new BackupException("Drive nüsxəsi üçün 028 miqrasiyası tətbiq olunmayıb.");
        }
        if (rows == 0) throw new BackupNotConfiguredException();
    }

    public async Task<IReadOnlyList<BackupDriveRecordRow>> ReadRecordsAsync(
        TenantScope scope, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return Array.Empty<BackupDriveRecordRow>();
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(RecordStatesSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = ids.ToArray();
            var rows = new List<BackupDriveRecordRow>(ids.Count);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                rows.Add(new BackupDriveRecordRow(
                    r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetBoolean(5),
                    r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)));
            return rows;
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return Array.Empty<BackupDriveRecordRow>();
        }
    }

    public async Task<BackupDriveClaim?> TryClaimNextAsync(
        TenantScope scope, string machine, IReadOnlyCollection<Guid> skip, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(ClaimNextSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@machine", NpgsqlDbType.Text).Value = machine;
            cmd.Parameters.Add("@skip", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = skip.ToArray();
            cmd.Parameters.Add("@lease", NpgsqlDbType.Interval).Value = BackupDrivePolicy.ClaimLease;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await r.ReadAsync(ct).ConfigureAwait(false) ? new BackupDriveClaim(r.GetGuid(0), r.GetString(1)) : null;
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    public Task MarkUploadedAsync(TenantScope scope, Guid recordId, string fileId, Guid connectionId, CancellationToken ct) =>
        ExecAsync(scope, MarkUploadedSql, cmd =>
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId;
            cmd.Parameters.Add("@file", NpgsqlDbType.Text).Value = fileId;
            cmd.Parameters.Add("@conn", NpgsqlDbType.Uuid).Value = connectionId;
        }, ct);

    public Task ReleaseWithErrorAsync(TenantScope scope, Guid recordId, string error, CancellationToken ct) =>
        ExecAsync(scope, ReleaseWithErrorSql, cmd =>
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId;
            // Mətn ekranda bir sətirdir; uzun HTTP gövdəsi bazanı və ekranı doldurmasın.
            cmd.Parameters.Add("@error", NpgsqlDbType.Text).Value = error.Length > 400 ? error[..400] : error;
        }, ct);

    public Task ReleaseAsync(TenantScope scope, Guid recordId, CancellationToken ct) =>
        ExecAsync(scope, ReleaseSql, cmd => cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId, ct);

    public async Task<BackupDriveSummary?> ReadSummaryAsync(TenantScope scope, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SummarySql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return new BackupDriveSummary(null, null, null);
            return new BackupDriveSummary(
                r.IsDBNull(0) ? null : r.GetFieldValue<DateTimeOffset>(0),
                r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1),
                r.IsDBNull(2) ? null : r.GetString(2));
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    public async Task<BackupDriveRef?> ReadDriveRefAsync(TenantScope scope, Guid recordId, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(DriveRefSql, session.Connection);
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = recordId;
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false) || r.IsDBNull(0)) return null;
            return new BackupDriveRef(r.GetString(0), r.IsDBNull(1) ? null : r.GetGuid(1));
        }
        catch (PostgresException ex) when (IsMigrationMissing(ex))
        {
            return null;
        }
    }

    private async Task ExecAsync(TenantScope scope, string sql, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(sql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
        bind(cmd);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<TenantScopedNpgsqlSession> OpenAsync(TenantScope scope, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
                  ?? throw new BackupException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        return await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary><c>42703</c> — sütun yoxdur: 028 tətbiq olunmayıb (jurnalda bir sətir, səs-küy yox).</summary>
    private bool IsMigrationMissing(PostgresException ex)
    {
        if (ex.SqlState != PostgresErrorCodes.UndefinedColumn) return false;
        _log.LogDebug("BACKUP_DRIVE_MIGRATION_MISSING — 028 tətbiq olunmayıb.");
        return true;
    }
}
