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
/// qurulur; restore izi də scope daxilində yazılır (<c>backup_records.restored_at/by</c>).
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
    private bool? _tableExists;

    private readonly ISystemLimits? _limits;

    /// <param name="limits">
    /// <c>BACKUP_RETENTION_DAYS</c> mənbəyi (#76/#89). Sinifin öz şərhi «DI wire olunanadək
    /// 30» deyirdi — wire HEÇ VAXT olunmamışdı, yəni saxlama müddəti müştəridən asılı
    /// olmayaraq həmişə 30 gün idi və dəyər birbaşa SQL-ə (`retention_until`) gedirdi.
    /// </param>
    public SupabaseBackupOperations(
        IConfigManager config, ILogger<SupabaseBackupOperations> log, ISystemLimits? limits = null)
    {
        _config = config;
        _log = log;
        _limits = limits;
    }

    /// <summary>Saxlama müddətini limitlərdən oxuyur; oxunmasa sinif sabiti qalır.</summary>
    private async Task<int> ResolveRetentionDaysAsync(TenantScope scope, CancellationToken ct)
    {
        if (_limits is null) return DefaultRetentionDays;
        try
        {
            var days = await _limits.GetIntAsync(scope, SystemLimitKey.BackupRetentionDays, ct)
                .ConfigureAwait(false);
            // 1–3650 gün: 0 nüsxəni DƏRHAL köhnəlmiş sayardı, 10 ildən uzunu isə disk yeyir.
            return days is > 0 and <= 3650 ? days : DefaultRetentionDays;
        }
        catch (Exception ex)
        {
            // Limit oxunmadısa nüsxə YENƏ yaradılır — saxlama müddəti defolt qalır.
            _log.LogDebug(ex, "BACKUP_RETENTION_FALLBACK");
            return DefaultRetentionDays;
        }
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
    public Task<BackupRecord> CreateAsync(Guid tenantId, BackupType backupType, CancellationToken ct = default) =>
        CreateAsync(TenantScope.FromTenantId(tenantId), backupType, ct);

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
        // #76/#89 — saxlama müddəti artıq Root parametrindən gəlir.
        var retentionDays = await ResolveRetentionDaysAsync(tenantScope, ct).ConfigureAwait(false);
        var record = new BackupRecord(
            id, tenantId, storageRef, sizeBytes: 0, checksum,
            backupType, now, retentionDays: retentionDays);

        // `created_at` göndərilmir — TIME-1 trigger yazır (`enforce_server_created_at`).
        // FAZA 6 / C-19: `retention_days` → `retention_until` (date, NOT NULL).
        // Tarix SERVER saatından hesablanır (`CURRENT_DATE`), klient saatından yox — saxlama
        // müddəti manipulyasiya oluna bilən lokal saata bağlanmamalıdır.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.backup_records
                (id, tenant_id, storage_ref, size_bytes, checksum,
                 backup_type, retention_until)
            VALUES
                (@id, @tenantId, @storageRef, @sizeBytes, @checksum,
                 @backupType, CURRENT_DATE + @retentionDays)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@storageRef", NpgsqlDbType.Text).Value = storageRef;
        cmd.Parameters.Add("@sizeBytes", NpgsqlDbType.Bigint).Value = 0L;
        cmd.Parameters.Add("@checksum", NpgsqlDbType.Text).Value = checksum;
        cmd.Parameters.Add("@backupType", NpgsqlDbType.Text).Value = SupabaseBackupCatalog.BackupTypeToDb(backupType);
        cmd.Parameters.Add("@retentionDays", NpgsqlDbType.Integer).Value = retentionDays;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return record;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope record.TenantId ilə uyğunlaşdırılır")]
    public Task RestoreAsync(BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default) =>
        RestoreAsync(
            TenantScope.FromTenantId(record!.TenantId),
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
        // FAZA 6 / T-17: `kompasos.backup_restore_events` canlı sxemdə YOXDUR. Bərpa izinin
        // real yeri elə `backup_records` sətrinin özüdür — orada `restored_at` və
        // `restored_by` sütunları var, yəni «kim, nə vaxt, hansı nöqtəyə bərpa etdi» sualı
        // tam cavablanır. Köhnə kod isə `42P01`-i tutub yalnız WARNING yazırdı — audit izi
        // faktiki olaraq HEÇ YERƏ düşmürdü.
        //
        // Hədəf DSN barmaq izi sətirdə saxlanmır (uyğun sütun yoxdur) — o, jurnala düşür;
        // DSN-in özü heç vaxt açıq yazılmır, çünki parol daşıya bilər.
        await using var cmd = new NpgsqlCommand(MarkRestoredSql, session.Connection);
        cmd.Parameters.Add("@backupId", NpgsqlDbType.Uuid).Value = record.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = record.TenantId;
        cmd.Parameters.Add("@actorId", NpgsqlDbType.Uuid).Value = actorId;
        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException(
                $"Bərpa izi yazıla bilmədi — `kompasos.backup_records` sətri tapılmadı (backup={record.Id:D}). "
                + "Audit izi olmadan bərpa tamamlanmış sayıla bilməz.");

        _log.LogInformation(
            "BACKUP_RESTORE_RECORDED tenant={Tenant} backup={Backup} actor={Actor} targetDsn={Fingerprint}",
            record.TenantId, record.Id, actorId, Sha256Hex(targetDsn));
    }

    /// <summary>
    /// Bərpa izinin yazılması — canlı sxemdə ayrıca hadisə cədvəli yoxdur, iz
    /// <c>backup_records</c> sətrinin <c>restored_at</c>/<c>restored_by</c> sütunlarındadır.
    /// </summary>
    public const string MarkRestoredSql = @"
        UPDATE kompasos.backup_records
           SET restored_at = now(), restored_by = @actorId
         WHERE id = @backupId AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    private static string Sha256Hex(string value)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value));
        return "sha256:" + Convert.ToHexString(bytes);
    }
}
