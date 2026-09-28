using KompasOS.Core.Domain.Policies;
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
/// <b>Niyə yalnız SELECT:</b> sətirləri nüsxə mühərriki yazır
/// (<see cref="KompasOS.Infrastructure.Backup.TenantBackupService"/>) — YALNIZ fayl yazılıb
/// yoxlanandan sonra. Əvvəlki «yazıcı» (<c>SupabaseBackupOperations</c>) faylsız
/// <c>pending://</c> sətri yazırdı və silinib (canlı QA, 2026-09-27).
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
    private bool? _tableExists;

    public SupabaseBackupCatalog(IConfigManager config, ILogger<SupabaseBackupCatalog> log)
    {
        _config = config;
        _log = log;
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
        ListAvailableAsync(TenantScope.FromTenantId(tenantId), limit, ct);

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
        // FAZA 6 / C-19: canlıda `retention_days` YOXDUR — saxlama müddəti mütləq TARİX kimi
        // (`retention_until date`, NOT NULL) saxlanılır. Domen isə GÜN SAYI gözləyir, ona görə
        // fərq SQL-də hesablanır. Mənfi dəyər (müddəti keçmiş nüsxə) 0-a sıxılır: domen
        // «mənfi saxlama» anlayışını tanımır.
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, storage_ref, COALESCE(size_bytes, 0), checksum,
                   backup_type, created_at,
                   GREATEST((retention_until - created_at::date), 0) AS retention_days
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

    /// <summary>
    /// Bazadakı <c>backup_type</c> → domen növü.
    /// <para>
    /// <b>Canlı yoxlama (2026-09-28):</b> bu xəritə əvvəl <c>NIGHTLY</c> yazır/oxuyurdu, bazanın
    /// <c>backup_records_backup_type_check</c> məhdudiyyəti isə yalnız <c>NIGHTLY_AUTO</c>,
    /// <c>PRE_MIGRATION</c>, <c>MANUAL</c> qəbul edir. Nəticə: gecə nüsxəsinin faylı tam yazılıb
    /// yoxlanılırdı, qeyd sətri isə <c>23514</c> ilə düşürdü — nüsxə heç vaxt «uğurlu» sayılmır və
    /// işçi hər turda yenisini alırdı. Köhnə <c>NIGHTLY</c> oxumada qəbul edilir (zərəri yoxdur).
    /// Qapı: <c>BackupTypeMatchesTheSchemaTests</c>.
    /// </para>
    /// </summary>
    internal static BackupType BackupTypeFromDb(string s) => s?.ToUpperInvariant() switch
    {
        "NIGHTLY_AUTO" or "NIGHTLY" => BackupType.Nightly,
        "MANUAL" => BackupType.Manual,
        "PRE_MIGRATION" => BackupType.PreMigration,
        _ => throw new NotSupportedException($"Naməlum backup növü DB-dən gəldi: {s}"),
    };

    internal static string BackupTypeToDb(BackupType t) => t switch
    {
        BackupType.Nightly => "NIGHTLY_AUTO",
        BackupType.Manual => "MANUAL",
        BackupType.PreMigration => "PRE_MIGRATION",
        _ => throw new ArgumentOutOfRangeException(nameof(t), t, "Naməlum backup növü."),
    };
}
