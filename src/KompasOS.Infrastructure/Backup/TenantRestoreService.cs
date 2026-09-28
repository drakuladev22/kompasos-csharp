using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// Ehtiyat nüsxəni YENİ (boş) bazaya bərpa edir — <see cref="IBackupRestore"/>.
///
/// <para>
/// <b>Ardıcıllıq və hər addımın səbəbi:</b>
/// <list type="number">
/// <item>Fayl bərpa şifrəsi ilə açılır və TAM yoxlanılır (<see cref="TenantBackupService.VerifyFile"/>) —
///   zədəli fayldan yarımçıq baza qurmaqdansa, heç başlamamaq.</item>
/// <item>Hədəf boş olmalıdır: <c>kompasos</c> sxemi yoxdur və ya orada heç bir şirkət yoxdur.
///   Doldurulmuş bazanın üstünə yazmaq audit-kritik cədvəllərdə sükutla birləşdirmə olardı.</item>
/// <item>Sxem paketlə gələn miqrasiyalarla qurulur (<see cref="SqlMigrationRunner"/>) — onboarding ilə
///   eyni fayllar, eyni qapı (<c>00-base-schema.sql</c> yalnız boş bazada).</item>
/// <item>Uyğunluq YÜKLƏMƏDƏN ƏVVƏL: manifestdəki hər cədvəl/sütun hədəfdə olmalı, hədəfin yeni
///   məcburi sütunu isə nüsxədə olmalıdır — yarıda sınmaqdansa, əvvəldən siyahı ilə imtina.</item>
/// <item>Yükləmə TƏK tranzaksiyadadır, <c>session_replication_role = replica</c> ilə: trigger-lər
///   atəşlənmir. Əks halda <c>enforce_server_created_at</c> hər audit/cərimə sətrinin vaxtını
///   «indi» ilə əvəzləyərdi, seed trigger-ləri isə nüsxədəki sətirlərlə toqquşan dublikat yaradardı.</item>
/// <item>Trigger-lər (FK yoxlamaları da onlardır) söndürüldüyü üçün bütövlük ÖZÜMÜZ yoxlanılır:
///   hər cədvəlin sayı manifestlə, hər xarici açar hədəflə. Bir uyğunsuzluq — tam geri qaytarma.</item>
/// <item>Sequence-lər yüklənmiş ən böyük dəyərdən sonraya qurulur — əks halda ilk yeni audit
///   sətri mövcud id ilə toqquşardı.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Cari sistemə toxunmur.</b> Mənbə yalnız fayldır, yazı yalnız hədəfə gedir — bərpa sağlam
/// sistemdə «nüsxəm həqiqətən açılırmı?» sınağı kimi də təhlükəsizdir. Proqramı bərpa olunmuş
/// bazaya keçirmək ayrıca, açıq addımdır (<see cref="IOnboardingConfigService"/>).
/// </para>
/// </summary>
public sealed class TenantRestoreService : IBackupRestore
{
    internal const string TableCountSql =
        "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'kompasos'";

    internal const string LicenseTableExistsSql =
        "SELECT to_regclass('kompasos.license_tenants') IS NOT NULL";

    internal const string TenantCountSql = "SELECT count(*) FROM kompasos.license_tenants";

    /// <summary>Hədəfin sütunları: generated? məcburi (NOT NULL, defoltsuz, identity deyil)?</summary>
    internal const string TargetColumnsSql = @"
        SELECT c.relname, a.attname,
               a.attgenerated <> ''                                          AS is_generated,
               a.attnotnull AND NOT a.atthasdef AND a.attidentity = ''       AS is_required
          FROM pg_attribute a
          JOIN pg_class c     ON c.oid = a.attrelid
          JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'kompasos' AND c.relkind IN ('r', 'p')
           AND a.attnum > 0 AND NOT a.attisdropped";

    /// <summary>
    /// Hər iki ucu <c>kompasos</c>-da olan xarici açarlar, sütunları sıra ilə (çox-sütunlu FK də).
    /// </summary>
    internal const string ForeignKeysSql = @"
        SELECT con.conname, cl.relname, pcl.relname,
               ARRAY(SELECT a.attname FROM unnest(con.conkey) WITH ORDINALITY k(num, ord)
                       JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.num
                      ORDER BY k.ord)::text[],
               ARRAY(SELECT a.attname FROM unnest(con.confkey) WITH ORDINALITY k(num, ord)
                       JOIN pg_attribute a ON a.attrelid = con.confrelid AND a.attnum = k.num
                      ORDER BY k.ord)::text[]
          FROM pg_constraint con
          JOIN pg_class cl      ON cl.oid = con.conrelid
          JOIN pg_namespace n   ON n.oid = cl.relnamespace
          JOIN pg_class pcl     ON pcl.oid = con.confrelid
          JOIN pg_namespace pn  ON pn.oid = pcl.relnamespace
         WHERE con.contype = 'f' AND n.nspname = 'kompasos' AND pn.nspname = 'kompasos'";

    /// <summary>Sequence-ə bağlı sütunlar (serial və identity).</summary>
    internal const string SequencesSql = @"
        SELECT c.relname, a.attname, pg_get_serial_sequence(format('kompasos.%I', c.relname), a.attname)
          FROM pg_attribute a
          JOIN pg_class c     ON c.oid = a.attrelid
          JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'kompasos' AND c.relkind IN ('r', 'p')
           AND a.attnum > 0 AND NOT a.attisdropped
           AND pg_get_serial_sequence(format('kompasos.%I', c.relname), a.attname) IS NOT NULL";

    /// <summary>
    /// Yükləmə sessiyası. <c>replica</c> — trigger-lər (FK daxil) atəşlənmir; qalan üçü ixracla EYNİ
    /// mətn formatıdır ki, tarix/vaxt dəyərləri dəyişmədən oxunsun.
    /// </summary>
    internal const string LoadSessionSql =
        "SET LOCAL session_replication_role = replica; " +
        "SET LOCAL search_path = kompasos, public; " +
        "SET LOCAL TimeZone = 'UTC'; SET LOCAL DateStyle = 'ISO, YMD'; SET LOCAL IntervalStyle = 'postgres'";

    /// <summary>
    /// Bərpanın izi hədəfin öz audit jurnalında (köhnə baza sıradan çıxmış ola bilər). Aktor
    /// yoxdur — bərpa login-siz aparılır, səlahiyyət bərpa şifrəsidir.
    /// </summary>
    internal const string AuditSql =
        "INSERT INTO kompasos.audit_logs (action, entity_type, actor_id, tenant_id, reason) " +
        "VALUES ('backup.restored', 'backup', NULL, @t, @reason)";

    private readonly ILoggerFactory _loggers;
    private readonly ILogger<TenantRestoreService> _log;
    private readonly string _migrationsDirectory;

    public TenantRestoreService(ILoggerFactory loggers, string? migrationsDirectory = null)
    {
        _loggers = loggers ?? throw new ArgumentNullException(nameof(loggers));
        _log = loggers.CreateLogger<TenantRestoreService>();
        // Onboarding ilə EYNİ yer — `.exe`-nin yanındakı `migrations\` (Inno Setup `{app}\migrations`).
        _migrationsDirectory = migrationsDirectory ?? Path.Combine(AppContext.BaseDirectory, "migrations");
    }

    public async Task<BackupRestoreResult> RestoreAsync(
        string filePath, string recoveryPassword, string targetDsn,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new BackupException("Nüsxə faylı tapılmadı.");
        if (string.IsNullOrEmpty(recoveryPassword))
            throw new BackupException("Bərpa şifrəsi daxil edilməyib.");
        if (string.IsNullOrWhiteSpace(targetDsn))
            throw new BackupException("Hədəf bazanın bağlantı sətri daxil edilməyib.");

        progress?.Report("Fayl açılır…");
        var dataKey = await Task.Run(() => OpenDataKey(filePath, recoveryPassword), ct).ConfigureAwait(false);
        try
        {
            progress?.Report("Nüsxə tam yoxlanılır…");
            var check = await Task.Run(() => TenantBackupService.VerifyFile(filePath, dataKey, privateKey: null), ct)
                .ConfigureAwait(false);
            if (!check.Verification.IsIntact || check.Manifest is null)
                throw new BackupException("Nüsxə yoxlamadan keçmədi — bərpa başlamadı: "
                                          + string.Join("; ", check.Verification.Problems.Take(5)));
            var manifest = check.Manifest;

            // Hədəf üçün YADDAŞDA ayrıca config — mərkəzi provider (Y-15) ondan ayrıca hovuz qurur,
            // bu kompüterin əsl config-inə və əsas hovuzuna toxunulmur. Miqrasiya runner-i də
            // eyni config-i işlədir, yəni bərpa boyu hədəfə bir hovuz gedir.
            var targetConfig = new TargetOnlyConfig(TargetConnectionString(targetDsn));
            var source = await NpgsqlDataSourceProvider.For(targetConfig, _loggers).GetAsync(ct).ConfigureAwait(false)
                ?? throw new BackupException("Hədəf bağlantı sətri oxunmadı.");

            progress?.Report("Hədəf baza yoxlanılır…");
            await RequireEmptyTargetAsync(source, ct).ConfigureAwait(false);

            progress?.Report("Hədəfdə sxem qurulur (miqrasiyalar)…");
            var targetMigrations = await ApplyMigrationsAsync(targetConfig, ct).ConfigureAwait(false);

            progress?.Report("Sxem uyğunluğu yoxlanılır…");
            var targetColumns = await ReadTargetColumnsAsync(source, ct).ConfigureAwait(false);
            var incompatible = CheckCompatibility(manifest, targetColumns);
            if (incompatible.Count > 0)
                throw new BackupException("Nüsxə bu proqram versiyasının sxeminə uyğun gəlmir — bərpa başlamadı: "
                                          + string.Join("; ", incompatible.Take(8))
                                          + (incompatible.Count > 8 ? $" (+{incompatible.Count - 8})" : ""));

            var secrets = await LoadAsync(source, filePath, dataKey, manifest, progress, ct).ConfigureAwait(false);

            var notes = BuildNotes(manifest, targetMigrations, secrets);
            _log.LogInformation(
                "BACKUP_RESTORED tenant={Tenant} tables={Tables} rows={Rows} snapshot={Snapshot:o} pepper={Pepper}",
                manifest.TenantId, manifest.Tables.Count, manifest.Tables.Sum(t => t.Rows), manifest.SnapshotAtUtc,
                secrets?.HashPepper is { Length: > 0 });

            return new BackupRestoreResult(
                manifest.TenantId, manifest.SnapshotAtUtc, manifest.Tables.Count, manifest.Tables.Sum(t => t.Rows),
                secrets is null ? null : new RestoredPepper(secrets.HashPepper, secrets.HashPepperPrevious),
                notes,
                secrets?.SecretKey is { Length: > 0 } key ? Convert.FromBase64String(key) : null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    // ═══════════════════════════ fayl ═══════════════════════════

    /// <summary>Başlıqdakı gizli açarı bərpa şifrəsi ilə açıb məlumat açarını çıxarır.</summary>
    internal static byte[] OpenDataKey(string path, string recoveryPassword)
    {
        using var file = File.OpenRead(path);
        var (header, _) = BackupFileFormat.ReadHeader(file);
        if (!string.Equals(header.Format, BackupFileHeader.FormatName, StringComparison.Ordinal))
            throw new BackupException("Bu fayl KompasOS ehtiyat nüsxəsi deyil.");
        using var rsa = BackupKeyring.OpenPrivateKey(header.PrivateKey, recoveryPassword);
        return BackupKeyring.UnwrapDataKey(rsa, Convert.FromBase64String(header.WrappedDataKey));
    }

    // ═══════════════════════════ hədəf ═══════════════════════════

    /// <summary>
    /// Hədəfin bağlantı sətri — onboarding ilə eyni TLS siyasəti (<see cref="DsnConverter"/>).
    /// Əmr vaxt həddi YOXDUR: böyük cədvəlin <c>COPY</c>-si dəqiqələr çəkə bilər və yarıda kəsilməsi
    /// tranzaksiyanı geri qaytarmaqdan başqa heç nə verməzdi. Dayandırma <c>CancellationToken</c> ilədir.
    /// </summary>
    internal static string TargetConnectionString(string dsn)
    {
        var b = new NpgsqlConnectionStringBuilder(DsnConverter.ToNpgsql(dsn))
        {
            CommandTimeout = 0,
            Timeout = 15,
            // Bərpa bir dəfəlikdir — boşda qalan bağlantılar hədəf bazada asılı qalmasın.
            Pooling = false,
        };
        if (string.IsNullOrWhiteSpace(b.Host))
            throw new BackupException("Hədəf bağlantı sətrində host yoxdur.");
        return b.ConnectionString;
    }

    private static async Task RequireEmptyTargetAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using var conn = await OpenAsync(source, ct).ConfigureAwait(false);
        var tables = await ScalarAsync<long>(conn, TableCountSql, ct).ConfigureAwait(false);
        if (tables == 0) return;

        if (!await ScalarAsync<bool>(conn, LicenseTableExistsSql, ct).ConfigureAwait(false))
            throw new BackupException(
                $"Hədəf bazada «kompasos» sxemi var ({tables} cədvəl), lakin KompasOS quraşdırması deyil — bərpa YALNIZ boş bazaya aparılır.");

        var tenants = await ScalarAsync<long>(conn, TenantCountSql, ct).ConfigureAwait(false);
        if (tenants > 0)
            throw new BackupException(
                $"Hədəf bazada artıq {tenants} şirkət var — bərpa mövcud məlumatın ÜSTÜNƏ yazmır. Boş baza seçin.");
    }

    private static async Task<NpgsqlConnection> OpenAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        try
        {
            return await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            // Parol və DSN mesaja düşmür — yalnız səbəbin növü.
            throw new BackupException("Hədəf bazaya qoşulmaq alınmadı: " + ex.Message.Split('\n')[0]);
        }
    }

    /// <summary>
    /// Miqrasiyalar hədəfə tətbiq olunur — runner-in öz qapısı ilə (baza sxemi yalnız boş bazada).
    /// Runner DSN-i config-dən oxuyur; burada YADDAŞDA qalan müvəqqəti config verilir, yəni bu
    /// kompüterin əsl config-inə və əsas bağlantı hovuzuna toxunulmur.
    /// </summary>
    private async Task<IReadOnlyList<string>> ApplyMigrationsAsync(IConfigManager targetConfig, CancellationToken ct)
    {
        var runner = new SqlMigrationRunner(targetConfig, _loggers.CreateLogger<SqlMigrationRunner>());
        var exclude = await runner.BaseSchemaExclusionAsync(ct).ConfigureAwait(false);
        var outcomes = await runner.ApplyAllAsync(_migrationsDirectory, ct, exclude).ConfigureAwait(false);
        var failed = outcomes.FirstOrDefault(o => o.Error is not null);
        if (failed is not null)
            throw new BackupException($"Hədəfdə sxem qurulmadı — {failed.FileName}: {failed.Error}");
        return outcomes.Select(o => o.FileName).ToList();
    }

    internal sealed record TargetColumn(bool Generated, bool Required);

    private static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, TargetColumn>>> ReadTargetColumnsAsync(
        NpgsqlDataSource source, CancellationToken ct)
    {
        var map = new Dictionary<string, Dictionary<string, TargetColumn>>(StringComparer.Ordinal);
        await using var conn = await OpenAsync(source, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(TargetColumnsSql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!map.TryGetValue(r.GetString(0), out var cols))
                map[r.GetString(0)] = cols = new Dictionary<string, TargetColumn>(StringComparer.Ordinal);
            cols[r.GetString(1)] = new TargetColumn(r.GetBoolean(2), r.GetBoolean(3));
        }
        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, TargetColumn>)kv.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Yükləmədən ƏVVƏL: manifestin hər cədvəli/sütunu hədəfdə varmı, generated deyilmi, süzgəcin
    /// sütunları varmı; hədəfin məcburi sütunu nüsxədə varmı. Saf funksiya — bazasız test olunur.
    /// <para>
    /// Manifestdəki adlar FAYLDAN gəlir; SQL-ə yalnız bu yoxlamadan keçəndən sonra düşür —
    /// hədəfdə olmayan ad heç vaxt sorğuya yazılmır.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<string> CheckCompatibility(
        BackupManifest manifest,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, TargetColumn>> target)
    {
        var problems = new List<string>();
        foreach (var table in manifest.Tables)
        {
            if (!target.TryGetValue(table.Name, out var cols))
            {
                problems.Add($"{table.Name}: hədəfdə cədvəl yoxdur");
                continue;
            }
            foreach (var column in table.Columns)
            {
                if (!cols.TryGetValue(column, out var info)) problems.Add($"{table.Name}.{column}: hədəfdə sütun yoxdur");
                else if (info.Generated) problems.Add($"{table.Name}.{column}: hədəfdə hesablanan sütundur");
            }
            if (table.Rows > 0)
                foreach (var (name, info) in cols)
                    if (info.Required && !table.Columns.Contains(name, StringComparer.Ordinal))
                        problems.Add($"{table.Name}.{name}: hədəfdə məcburi sütundur, nüsxədə yoxdur");

            var filter = ParseFilter(table.Filter);
            if (filter is null) { problems.Add($"{table.Name}: tanınmayan süzgəc «{table.Filter}»"); continue; }
            if (filter.Value.Owner is { } owner)
            {
                if (!cols.ContainsKey(owner)) problems.Add($"{table.Name}.{owner}: süzgəc sütunu hədəfdə yoxdur");
                if (!target.TryGetValue(filter.Value.Parent!, out var parentCols) || !parentCols.ContainsKey(filter.Value.ParentColumn!))
                    problems.Add($"{table.Name}: valideyn {filter.Value.Parent}.{filter.Value.ParentColumn} hədəfdə yoxdur");
            }
        }
        return problems;
    }

    /// <summary>
    /// Manifestin süzgəci: <c>tenant_id</c> → birbaşa (<c>Owner = null</c>); <c>sütun -> valideyn.sütun</c>
    /// → valideyn üzərindən. Tanınmayan forma <c>null</c>.
    /// </summary>
    internal static (string? Owner, string? Parent, string? ParentColumn)? ParseFilter(string filter)
    {
        if (filter == "tenant_id") return (null, null, null);
        var parts = filter.Split(" -> ", StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return null;
        var dot = parts[1].LastIndexOf('.');
        if (dot <= 0 || dot == parts[1].Length - 1 || parts[0].Length == 0) return null;
        return (parts[0], parts[1][..dot], parts[1][(dot + 1)..]);
    }

    // ═══════════════════════════ yükləmə ═══════════════════════════

    private async Task<BackupSecrets?> LoadAsync(
        NpgsqlDataSource source, string path, byte[] dataKey, BackupManifest manifest,
        IProgress<string>? progress, CancellationToken ct)
    {
        await using var conn = await OpenAsync(source, ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        try
        {
            await ExecAsync(conn, tx, LoadSessionSql, ct).ConfigureAwait(false);
        }
        catch (PostgresException px) when (px.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new BackupException(
                "Hədəf bazanın istifadəçisi trigger-ləri söndürə bilmir (session_replication_role). " +
                "Bərpa bazanın sahibi və ya superuser ilə aparılmalıdır (Supabase-də «postgres» istifadəçisi).");
        }

        // RLS: sahib olmayan istifadəçi ilə də yazı keçsin — siyasətlər bu GUC-u oxuyur.
        await using (var guc = new NpgsqlCommand("SELECT set_config('app.tenant_id', @t, true)", conn, tx))
        {
            guc.Parameters.Add("@t", NpgsqlDbType.Text).Value = manifest.TenantId.ToString();
            await guc.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }

        var byEntry = manifest.Tables.ToDictionary(t => t.Entry, StringComparer.Ordinal);
        BackupSecrets? secrets = null;
        var loaded = 0;

        await using (var file = File.OpenRead(path))
        {
            var (header, headerHash) = BackupFileFormat.ReadHeader(file);
            using var decrypt = new ChunkDecryptingStream(
                file, dataKey, headerHash, Convert.FromBase64String(header.NoncePrefix), header.ChunkSize);
            using var brotli = new BrotliStream(decrypt, CompressionMode.Decompress);
            var reader = new BackupContainerReader(brotli);
            while (reader.NextEntry() is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name == TenantBackupService.SecretsEntry)
                {
                    using var ms = new MemoryStream();
                    entry.Content.CopyTo(ms);
                    secrets = JsonSerializer.Deserialize<BackupSecrets>(ms.ToArray());
                    continue;
                }
                if (!byEntry.TryGetValue(entry.Name, out var table))
                {
                    entry.Content.CopyTo(Stream.Null);   // manifest.json
                    continue;
                }

                loaded++;
                progress?.Report($"Yüklənir: {table.Name} ({loaded}/{manifest.Tables.Count})");
                try
                {
                    await CopyInAsync(conn, table, entry.Content, ct).ConfigureAwait(false);
                }
                catch (PostgresException px)
                {
                    throw new BackupException($"{table.Name}: yüklənmədi — {px.MessageText}");
                }
            }
        }

        progress?.Report("Sətir sayları yoxlanılır…");
        var mismatches = new List<string>();
        foreach (var table in manifest.Tables)
        {
            await using var cmd = new NpgsqlCommand(CountSql(table), conn, tx);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = manifest.TenantId;
            var count = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            if (count != table.Rows) mismatches.Add($"{table.Name}: {count} ≠ {table.Rows}");
        }
        if (mismatches.Count > 0)
            throw new BackupException("Yüklənən sətir sayı nüsxədən fərqlidir — geri qaytarıldı: " + string.Join("; ", mismatches.Take(8)));

        progress?.Report("Xarici açarlar yoxlanılır…");
        var dangling = await DanglingReferencesAsync(conn, tx, manifest, ct).ConfigureAwait(false);
        if (dangling.Count > 0)
            throw new BackupException("Bərpa olunmuş məlumatda istinadı olmayan sətirlər var — geri qaytarıldı: "
                                      + string.Join("; ", dangling.Take(8)));

        progress?.Report("Sayğaclar (sequence) yenilənir…");
        await ResetSequencesAsync(conn, tx, ct).ConfigureAwait(false);

        await using (var audit = new NpgsqlCommand(AuditSql, conn, tx))
        {
            audit.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = manifest.TenantId;
            audit.Parameters.Add("@reason", NpgsqlDbType.Text).Value =
                $"Nüsxə {Path.GetFileName(path)} (snapshot {manifest.SnapshotAtUtc:yyyy-MM-dd HH:mm:ss} UTC): " +
                $"{manifest.Tables.Count} cədvəl, {manifest.Tables.Sum(t => t.Rows)} sətir";
            await audit.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        progress?.Report("Tamamlanır…");
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return secrets;
    }

    /// <summary>
    /// Bir cədvəlin CSV-si <c>COPY … FROM STDIN</c> ilə. Sütun siyahısı manifestdəndir (yoxlanılıb);
    /// hədəfdə əlavə sütun varsa o, öz defoltunu alır.
    /// </summary>
    private static async Task CopyInAsync(NpgsqlConnection conn, ManifestTable table, Stream csv, CancellationToken ct)
    {
        await using var writer = await conn.BeginTextImportAsync(CopySql(table), ct).ConfigureAwait(false);
        using var reader = new StreamReader(csv, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, 1 << 16, leaveOpen: true);
        var buffer = new char[1 << 16];
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            await writer.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
    }

    internal static string CopySql(ManifestTable table) =>
        $"COPY kompasos.{TenantTablePlan.QuoteIdent(table.Name)} " +
        $"({string.Join(", ", table.Columns.Select(TenantTablePlan.QuoteIdent))}) " +
        "FROM STDIN WITH (FORMAT csv, HEADER true)";

    /// <summary>İxracın süzgəci ilə EYNİ sayım — hədəfdə şablon/qlobal sətirlər sayılmır.</summary>
    internal static string CountSql(ManifestTable table)
    {
        var f = ParseFilter(table.Filter) ?? throw new BackupException($"{table.Name}: tanınmayan süzgəc");
        var name = TenantTablePlan.QuoteIdent(table.Name);
        return f.Owner is null
            ? $"SELECT count(*) FROM kompasos.{name} WHERE tenant_id = @t"
            : $"SELECT count(*) FROM kompasos.{name} WHERE {TenantTablePlan.QuoteIdent(f.Owner)} IN " +
              $"(SELECT p.{TenantTablePlan.QuoteIdent(f.ParentColumn!)} FROM kompasos.{TenantTablePlan.QuoteIdent(f.Parent!)} p WHERE p.tenant_id = @t)";
    }

    /// <summary>
    /// «Asılı» sətir: bütün FK sütunları doludur (MATCH SIMPLE), valideyndə isə uyğun sətir yoxdur.
    /// </summary>
    internal static string DanglingSql(string child, IReadOnlyList<string> childColumns, string parent, IReadOnlyList<string> parentColumns)
    {
        var notNull = string.Join(" AND ", childColumns.Select(c => $"c.{TenantTablePlan.QuoteIdent(c)} IS NOT NULL"));
        var match = string.Join(" AND ", childColumns.Zip(parentColumns,
            (c, p) => $"p.{TenantTablePlan.QuoteIdent(p)} = c.{TenantTablePlan.QuoteIdent(c)}"));
        return $"SELECT count(*) FROM kompasos.{TenantTablePlan.QuoteIdent(child)} c WHERE {notNull} " +
               $"AND NOT EXISTS (SELECT 1 FROM kompasos.{TenantTablePlan.QuoteIdent(parent)} p WHERE {match})";
    }

    private static async Task<IReadOnlyList<string>> DanglingReferencesAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, BackupManifest manifest, CancellationToken ct)
    {
        var restored = manifest.Tables.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var fks = new List<(string Name, string Child, string Parent, string[] ChildCols, string[] ParentCols)>();
        await using (var cmd = new NpgsqlCommand(ForeignKeysSql, conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                fks.Add((r.GetString(0), r.GetString(1), r.GetString(2),
                    r.GetFieldValue<string[]>(3), r.GetFieldValue<string[]>(4)));

        var problems = new List<string>();
        foreach (var fk in fks.Where(f => restored.Contains(f.Child)))
        {
            await using var cmd = new NpgsqlCommand(DanglingSql(fk.Child, fk.ChildCols, fk.Parent, fk.ParentCols), conn, tx);
            var count = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            if (count > 0) problems.Add($"{fk.Child} → {fk.Parent} ({fk.Name}): {count} sətir");
        }
        return problems;
    }

    private static async Task ResetSequencesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var sequences = new List<(string Table, string Column, string Sequence)>();
        await using (var cmd = new NpgsqlCommand(SequencesSql, conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                sequences.Add((r.GetString(0), r.GetString(1), r.GetString(2)));

        foreach (var (table, column, sequence) in sequences)
        {
            // setval(…, max+1, false) — növbəti nextval tam olaraq max+1 verir; boş cədvəldə 1.
            await using var cmd = new NpgsqlCommand(
                $"SELECT setval(@seq::regclass, COALESCE(max({TenantTablePlan.QuoteIdent(column)}), 0) + 1, false) " +
                $"FROM kompasos.{TenantTablePlan.QuoteIdent(table)}", conn, tx);
            cmd.Parameters.Add("@seq", NpgsqlDbType.Text).Value = sequence;
            await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }
    }

    // ═══════════════════════════ hesabat ═══════════════════════════

    internal static IReadOnlyList<string> BuildNotes(
        BackupManifest manifest, IReadOnlyList<string> targetMigrations, BackupSecrets? secrets)
    {
        var notes = new List<string>();
        if (secrets?.HashPepper is not { Length: > 0 })
            notes.Add("Bu nüsxədə parol/PIN pepper-i yoxdur (köhnə format) — yeni kompüterdə hesabların " +
                      "parolları sıfırlanmalı olacaq. Eyni kompüterdə, köhnə config ilə girişlər işləyir.");
        if (secrets?.SecretKey is not { Length: > 0 })
            notes.Add("Bu nüsxədə sirr açarı yoxdur (köhnə format) — yeni kompüterdə üz qeydiyyatı, Telegram, " +
                      "SMTP, Drive və 1C sirləri açılmayacaq, yenidən daxil edilməlidir. Nüsxəni alan kompüterdə işləyir.");

        var newer = targetMigrations
            .Where(m => !manifest.Migrations.Contains(m, StringComparer.OrdinalIgnoreCase))
            .Where(m => !string.Equals(m, SqlMigrationRunner.BaseSchemaFileName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (newer.Count > 0)
            notes.Add("Nüsxədən SONRA gələn miqrasiyalar: " + string.Join(", ", newer) +
                      ". Onların şirkətə aid defolt sətirləri (məs. yeni Root parametrləri) yazılmayıb — " +
                      "proqram bu hallarda defolt dəyərlərlə işləyir.");

        if (manifest.ExcludedGlobalTables.Count > 0)
            notes.Add("Qlobal kataloqlar nüsxəyə daxil deyil, hədəfin öz quraşdırmasından gəlir: " +
                      string.Join(", ", manifest.ExcludedGlobalTables) + ".");
        return notes;
    }

    // ═══════════════════════════ köməkçilər ═══════════════════════════

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <summary>
    /// Yalnız hədəf DSN-ini daşıyan, YADDAŞDA qalan config — miqrasiya runner-i üçün. Diskə
    /// yazılmır, <see cref="Exists"/> <c>false</c>-dır.
    /// </summary>
    private sealed class TargetOnlyConfig : IConfigManager
    {
        private readonly KompasConfig _config;
        public TargetOnlyConfig(string dsn) => _config = new KompasConfig(
            PostgresDsn: dsn, TenantSupabaseUrl: null, TenantSupabaseAnonKey: null,
            VendorSupabaseUrl: null, VendorSupabaseAnonKey: null, DeviceUuid: "restore-target");
        public bool Exists => false;
        public string ConfigFilePath => "(bərpa hədəfi — yaddaşda)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(_config);
    }
}
