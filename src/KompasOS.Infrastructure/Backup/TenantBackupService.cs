using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// ŞİRKƏTİN EHTİYAT NÜSXƏSİ — faktiki fayl yazan, oxuyub yoxlayan və qeyd edən mühərrik.
///
/// <para>
/// <b>Nə sınmışdı (canlı QA, 2026-09-27):</b> köhnə <c>SupabaseBackupOperations</c> yalnız
/// <c>pending://</c> sətri yazırdı (0 MB), «bərpa» isə <c>restored_at</c>-ı möhürləyirdi.
/// Sənədlərdəki <c>NightlyBackupService</c> kodda ÜMUMİYYƏTLƏ yox idi — müştərinin bir dənə də
/// həqiqi nüsxəsi yox idi, ekran isə bərpa nöqtəsi göstərirdi.
/// </para>
///
/// <para>
/// <b>Axın (bir nüsxə):</b>
/// <list type="number">
///   <item>Qovluq BU kompüterdən yazıla bilirmi — yoxsa dərhal açıq səbəblə imtina.</item>
///   <item>Tək bağlantıda <c>REPEATABLE READ READ ONLY</c> tranzaksiya: bütün cədvəllər EYNİ
///   anın görüntüsündəndir (cərimə ilə onun etirazı bir-birinə uyğun gəlir).</item>
///   <item>Həmin tranzaksiyada şirkət üçün məsləhət kilidi — ikinci kompüter paralel
///   başlamır, kilidi görüb keçir.</item>
///   <item>Hər cədvəl <c>COPY … CSV</c> ilə axınla: konteyner → Brotli → AES-GCM parçaları →
///   <c>.partial</c> fayl. Yaddaşa bütöv cədvəl yığılmır.</item>
///   <item>Fayl YENİDƏN OXUNUR və açılır (yaddaşdakı məlumat açarı ilə): hər cədvəlin
///   SHA-256-sı və sətir sayı manifestlə tutuşdurulur. Uyğun deyilsə fayl silinir.</item>
///   <item>Yalnız bundan sonra ad dəyişir (<c>.kbak</c>) və <c>backup_records</c> sətri
///   İKİNCİ bağlantıdan yazılır — kilid hələ tutulu ikən, yəni başqa kompüter kilidi
///   alanda bu nüsxəni artıq görür.</item>
///   <item>Saxlama müddəti keçmiş fayllar və sətirlər silinir.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Pooler:</b> nüsxə ən çox İKİ bağlantı tutur (oxu tranzaksiyası + qeyd yazısı) və
/// cədvəlləri ARDICIL ixrac edir — paralel ixrac 15 bağlantılıq sessiya pooler-ini tükədərdi.
/// </para>
/// </summary>
public sealed class TenantBackupService : TenantScopedRepositoryBase, IBackupOperations, IBackupSetup
{
    /// <summary>
    /// Qovluq/fayl yoxlamasının vaxt həddi. <b>Root parametri DEYİL</b>: biznes həddi deyil,
    /// ekranın cavab verməsi üçün fayl sistemi sorğusunun sərhədidir — əlçatmaz şəbəkə
    /// qovluğunda Windows bir sorğunu dəqiqələrlə gözlədə bilər.
    /// </summary>
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>FALLBACK — həqiqi mənbə <c>system_limits.BACKUP_DUMP_TIMEOUT_SECONDS</c>.</summary>
    private const int DefaultDumpTimeoutSeconds = 3600;

    /// <summary>FALLBACK — həqiqi mənbə <c>system_limits.BACKUP_RETENTION_DAYS</c> / <c>BACKUP_MIN_RETENTION_DAYS</c>.</summary>
    private const int DefaultRetentionDays = 30;

    internal const string FileExtension = ".kbak";
    private const string PartialSuffix = ".partial";
    internal const string ManifestEntry = "manifest.json";

    /// <summary>
    /// Parol/PIN hash pepper-i (<see cref="BackupSecrets"/>). Konteynerin İÇİNDƏDİR, yəni
    /// məlumat açarı ilə şifrələnib və yalnız bərpa şifrəsi ilə açılır — başlıqda deyil.
    /// </summary>
    internal const string SecretsEntry = "secrets.json";

    private readonly IConfigManager _config;
    private readonly IServerClock _clock;
    private readonly ILogger<TenantBackupService> _log;
    private readonly ISystemLimits? _limits;
    private readonly Security.SecretCipher? _cipher;

    /// <summary>
    /// Saxlamada nüsxənin Drive faylını ƏVVƏL silmək üçün. <c>null</c> — Drive-sız quraşdırma
    /// (və testlər): saxlama əvvəlki kimi işləyir.
    /// </summary>
    private readonly IBackupDriveCopyCleaner? _driveCleaner;

    /// <param name="cipher">Sirr açarı nüsxəyə yazılsın deyə. <c>null</c> = açarsız nüsxə (köhnə davranış).</param>
    /// <param name="driveCleaner">Bax <see cref="_driveCleaner"/>.</param>
    public TenantBackupService(
        IConfigManager config, IServerClock clock, ILogger<TenantBackupService> log, ISystemLimits? limits = null,
        Security.SecretCipher? cipher = null, IBackupDriveCopyCleaner? driveCleaner = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _limits = limits;
        _cipher = cipher;
        _driveCleaner = driveCleaner;
    }

    // ═══════════════════════════ quraşdırma ═══════════════════════════

    internal const string SelectSettingsSql = @"
        SELECT s.tenant_id, s.folder_path, s.public_key, s.protected_private_key, s.key_fingerprint,
               s.configured_at, s.last_success_at, s.last_error, s.last_error_at
          FROM kompasos.backup_settings s
         WHERE s.tenant_id = @t";

    internal const string InsertSettingsSql = @"
        INSERT INTO kompasos.backup_settings
            (tenant_id, folder_path, public_key, protected_private_key, key_fingerprint, configured_by)
        VALUES (@t, @folder, @pub, @priv, @fp, @actor)
        ON CONFLICT (tenant_id) DO NOTHING";

    internal const string UpdateFolderSql = @"
        UPDATE kompasos.backup_settings
           SET folder_path = @folder, configured_by = @actor, updated_at = now()
         WHERE tenant_id = @t";

    internal const string UpdatePrivateKeySql = @"
        UPDATE kompasos.backup_settings
           SET protected_private_key = @priv, configured_by = @actor, updated_at = now()
         WHERE tenant_id = @t AND key_fingerprint = @fp";

    internal const string RecordSuccessSql = @"
        UPDATE kompasos.backup_settings
           SET last_success_at = now(), last_error = NULL, last_error_at = NULL
         WHERE tenant_id = @t";

    internal const string RecordFailureSql = @"
        UPDATE kompasos.backup_settings
           SET last_error = @error, last_error_at = now()
         WHERE tenant_id = @t";

    public async Task<BackupSettings?> GetSettingsAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        var row = await LoadSettingsRowAsync(tenantScope, ct).ConfigureAwait(false);
        return row?.Settings;
    }

    public async Task<BackupSettings> ConfigureAsync(
        TenantScope tenantScope, string folderPath, string recoveryPassword, Guid actorId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        RequireTenant(tenantScope);
        await RequireWritableAsync(folderPath, tenantScope.TenantId, ct).ConfigureAwait(false);

        // Argon2 (64 MiB) + RSA-3072 generasiyası CPU-dur — UI sapını tutmasın.
        var (publicKey, privateKey, fingerprint) = await Task.Run(
            () => BackupKeyring.CreateKeyPair(recoveryPassword), ct).ConfigureAwait(false);

        await using (var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false))
        await using (var cmd = new NpgsqlCommand(InsertSettingsSql, session.Connection))
        {
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
            cmd.Parameters.Add("@folder", NpgsqlDbType.Text).Value = folderPath;
            cmd.Parameters.Add("@pub", NpgsqlDbType.Bytea).Value = publicKey;
            cmd.Parameters.Add("@priv", NpgsqlDbType.Text).Value = privateKey.ToJson();
            cmd.Parameters.Add("@fp", NpgsqlDbType.Text).Value = fingerprint;
            cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = actorId;
            if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
                // Mövcud açarı sükutla əvəzləsəydik, köhnə nüsxələr yeni şifrə ilə açılmazdı.
                throw new BackupException(
                    "Ehtiyat nüsxə artıq quraşdırılıb — qovluğu və ya şifrəni ayrıca dəyişin.");
        }

        _log.LogInformation("BACKUP_CONFIGURED tenant={Tenant} fingerprint={Fingerprint}", tenantScope.TenantId, fingerprint);
        return (await GetSettingsAsync(tenantScope, ct).ConfigureAwait(false))!;
    }

    public async Task<BackupSettings> ChangeFolderAsync(
        TenantScope tenantScope, string folderPath, Guid actorId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        RequireTenant(tenantScope);
        await RequireWritableAsync(folderPath, tenantScope.TenantId, ct).ConfigureAwait(false);

        await using (var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false))
        await using (var cmd = new NpgsqlCommand(UpdateFolderSql, session.Connection))
        {
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
            cmd.Parameters.Add("@folder", NpgsqlDbType.Text).Value = folderPath;
            cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = actorId;
            if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
                throw new BackupNotConfiguredException();
        }
        return (await GetSettingsAsync(tenantScope, ct).ConfigureAwait(false))!;
    }

    public async Task ChangePasswordAsync(
        TenantScope tenantScope, string currentPassword, string newPassword, Guid actorId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        RequireTenant(tenantScope);
        var row = await LoadSettingsRowAsync(tenantScope, ct).ConfigureAwait(false)
            ?? throw new BackupNotConfiguredException();

        var reprotected = await Task.Run(
            () => BackupKeyring.Reprotect(row.PrivateKey, currentPassword, newPassword), ct).ConfigureAwait(false);

        await using var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpdatePrivateKeySql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@priv", NpgsqlDbType.Text).Value = reprotected.ToJson();
        cmd.Parameters.Add("@fp", NpgsqlDbType.Text).Value = row.Settings.KeyFingerprint;
        cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = actorId;
        // Barmaq izi şərti: arada başqa kompüter açarı dəyişibsə (yenidən quraşdırma),
        // köhnə açarın yeni şifrəsi yeni açarın üstünə yazılmasın.
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
            throw new BackupException("Açar arada dəyişib — ekranı yeniləyib yenidən cəhd edin.");
    }

    public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
        WithTimeout(() => Probe(folderPath, tenantId),
            new BackupFolderProbe(false, $"qovluq {ProbeTimeout.TotalSeconds:0} saniyədə cavab vermədi"), ct);

    // ═══════════════════════════ nüsxə ═══════════════════════════

    public async Task<BackupRecord> CreateAsync(TenantScope tenantScope, BackupType backupType, CancellationToken ct = default)
    {
        var record = (await CreateCoreAsync(tenantScope, backupType, satisfiedSince: null, ct).ConfigureAwait(false))!;
        // Nüsxə sessiyası artıq bağlıdır — saxlama (Drive silməsi ilə) bağlantı tutmur.
        await PruneExpiredAsync(tenantScope, CancellationToken.None).ConfigureAwait(false);
        return record;
    }

    /// <summary>
    /// Gecə nüsxəsi — kilid ALINDIQDAN SONRA yuva yenidən yoxlanılır: <paramref name="slot"/>-dan
    /// sonra uğurlu nüsxə varsa <c>null</c> (başqa kompüter bizdən qabaq götürüb). Yoxlama
    /// kilidin içində olmasaydı, iki kompüter növbə ilə eyni günün nüsxəsini iki dəfə alardı.
    /// </summary>
    public async Task<BackupRecord?> CreateNightlyIfDueAsync(TenantScope tenantScope, DateTimeOffset slot, CancellationToken ct = default)
    {
        var record = await CreateCoreAsync(tenantScope, BackupType.Nightly, slot, ct).ConfigureAwait(false);
        // Başqa kompüter bizdən qabaq götürübsə (null) saxlamanı da o edib.
        if (record is not null) await PruneExpiredAsync(tenantScope, CancellationToken.None).ConfigureAwait(false);
        return record;
    }

    private async Task<BackupRecord?> CreateCoreAsync(
        TenantScope tenantScope, BackupType backupType, DateTimeOffset? satisfiedSince, CancellationToken ct)
    {
        AssertTenantScope(tenantScope);
        RequireTenant(tenantScope);
        var tenantId = tenantScope.TenantId;

        var row = await LoadSettingsRowAsync(tenantScope, ct).ConfigureAwait(false)
            ?? throw new BackupNotConfiguredException();
        var folder = TenantFolder(row.Settings.FolderPath, tenantId);
        await RequireWritableAsync(row.Settings.FolderPath, tenantId, ct).ConfigureAwait(false);

        var (_, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new BackupException("Server vaxtı təsdiqlənmədi — nüsxə alınmır (fayl adı və saxlama müddəti vaxta bağlıdır).");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(await DumpTimeoutSecondsAsync(tenantScope, ct).ConfigureAwait(false)));
        var token = timeout.Token;

        string? partialPath = null;
        var dataKey = BackupKeyring.NewDataKey();
        try
        {
            var src = await RequireSourceAsync(ct).ConfigureAwait(false);
            await using var session = await src.OpenScopedAsync(tenantScope, token).ConfigureAwait(false);
            await using var tx = await session.Connection
                .BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false);
            await ExecAsync(session.Connection, tx, "SET TRANSACTION READ ONLY", token).ConfigureAwait(false);

            if (!await TryLockAsync(session.Connection, tx, tenantId, token).ConfigureAwait(false))
                throw new BackupAlreadyRunningException();

            // Kilid bizdədir — bu şirkətin qovluğuna indi HEÇ KİM yazmır. Qalan `.partial` ölmüş
            // qaçışdandır (proses dayandırılıb, kompüter sönüb) və heç vaxt tamamlanmayacaq.
            RemoveStalePartials(folder);

            if (satisfiedSince is DateTimeOffset since
                && await LatestSuccessAsync(session.Connection, tx, tenantId, token).ConfigureAwait(false) is DateTimeOffset latest
                && latest >= since)
            {
                _log.LogInformation("BACKUP_NIGHTLY_ALREADY_TAKEN tenant={Tenant} latest={Latest}", tenantId, latest);
                return null;
            }

            // Sabit sessiya formatı: tarix/vaxt, onluq və binar sütunlar hər quraşdırmada EYNİ
            // mətnə çevrilsin — bərpa zamanı dəyər dəyişməsin (vaxt qurşağı, float dəqiqliyi).
            await ExecAsync(session.Connection, tx,
                "SET LOCAL TimeZone = 'UTC'; SET LOCAL DateStyle = 'ISO, YMD'; SET LOCAL IntervalStyle = 'postgres'; " +
                "SET LOCAL extra_float_digits = 3; SET LOCAL bytea_output = 'hex'", token).ConfigureAwait(false);

            var snapshotAt = await ScalarAsync<DateTimeOffset>(session.Connection, tx, "SELECT now()", token).ConfigureAwait(false);
            var migrations = await MigrationsAsync(session.Connection, tx, token).ConfigureAwait(false);
            var plan = await TenantTablePlan.DiscoverAsync(session.Connection, tx, token).ConfigureAwait(false);

            var fileName = $"kompasos-{snapshotAt.UtcDateTime:yyyyMMdd-HHmmss}-{(backupType == BackupType.Nightly ? "nightly" : "manual")}{FileExtension}";
            var finalPath = Path.Combine(folder, fileName);
            partialPath = finalPath + PartialSuffix;

            var header = new BackupFileHeader(
                BackupFileHeader.FormatName, tenantId, snapshotAt.ToUniversalTime(),
                backupType.ToString(), AppVersion(), row.Settings.KeyFingerprint,
                BackupFileFormat.DefaultChunkSize,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(4)),
                Convert.ToBase64String(BackupKeyring.WrapDataKey(row.PublicKey, dataKey)),
                row.PrivateKey);

            // Pepper nüsxəyə düşür (sahibin qərarı 2026-09-28): o, bazada deyil, bu kompüterin
            // config-indədir və onsuz yeni kompüterdə bərpa olunmuş bazaya heç kim girə bilməzdi.
            // Sirr açarı da (2026-09-28): bazadakı şifrəli sirləri yalnız o açar. Konteyner onsuz da
            // məlumat açarı ilə şifrəlidir — açar faylın açıq hissəsinə düşmür.
            var cfg = await _config.LoadAsync(token).ConfigureAwait(false);
            var secrets = cfg is null ? null : new BackupSecrets(cfg.HashPepper, cfg.HashPepperPrevious,
                _cipher is not null && OperatingSystem.IsWindows() ? Convert.ToBase64String(_cipher.ExportKey()) : null);

            var manifest = await WriteFileAsync(
                partialPath, header, dataKey, plan, session.Connection, tenantId, snapshotAt, migrations, secrets, token)
                .ConfigureAwait(false);

            // Oxuyub yoxla — sətir YALNIZ yoxlanmış fayl üçün yazılır.
            var check = await Task.Run(() => VerifyFile(partialPath, dataKey, privateKey: null), token).ConfigureAwait(false);
            if (!check.Verification.IsIntact)
                throw new BackupException("Yazılmış nüsxə yoxlamadan keçmədi: " + string.Join("; ", check.Verification.Problems));

            File.Move(partialPath, finalPath);
            partialPath = null;

            var retentionDays = await RetentionDaysAsync(tenantScope, token).ConfigureAwait(false);
            var record = new BackupRecord(
                Guid.NewGuid(), tenantId, finalPath, check.FileSize, "sha256:" + check.FileSha256,
                backupType, snapshotAt.ToUniversalTime(), retentionDays);

            // İKİNCİ bağlantı: oxu tranzaksiyası READ ONLY-dir və kilidi o tutur. Sətir kilid
            // açılmazdan ƏVVƏL yazılmalıdır — başqa kompüter kilidi alanda bu nüsxəni görsün.
            await InsertRecordAsync(tenantScope, record, token).ConfigureAwait(false);
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

            await RecordOutcomeAsync(tenantScope, error: null, CancellationToken.None).ConfigureAwait(false);
            _log.LogInformation(
                "BACKUP_CREATED tenant={Tenant} type={Type} tables={Tables} rows={Rows} bytes={Bytes} file={File}",
                tenantId, backupType, manifest.Tables.Count, manifest.Tables.Sum(t => t.Rows), check.FileSize, fileName);

            // Saxlama BURADA DEYİL, çağıranda (CreateAsync / CreateNightlyIfDueAsync): bu blokda nüsxə
            // sessiyası hələ açıqdır, saxlama isə Drive faylını silmək üçün şəbəkəyə çıxır — pooler-in
            // 15 bağlantısından biri Drive cavabını gözləməməlidir (final review #4).
            return record;
        }
        catch (BackupAlreadyRunningException)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            var message = "Nüsxə vaxt həddini (BACKUP_DUMP_TIMEOUT_SECONDS) aşdı və dayandırıldı.";
            await RecordOutcomeAsync(tenantScope, message, CancellationToken.None).ConfigureAwait(false);
            throw new BackupException(message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await RecordOutcomeAsync(tenantScope, Describe(ex), CancellationToken.None).ConfigureAwait(false);
            _log.LogError(ex, "BACKUP_FAILED tenant={Tenant} type={Type}", tenantId, backupType);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
            if (partialPath is not null) TryDelete(partialPath);
        }
    }

    private static Task<BackupManifest> WriteFileAsync(
        string path, BackupFileHeader header, byte[] dataKey, TenantTablePlan plan,
        NpgsqlConnection conn, Guid tenantId, DateTimeOffset snapshotAt, IReadOnlyList<string> migrations,
        BackupSecrets? secrets, CancellationToken ct) =>
        WriteBackupFileAsync(path, header, dataKey,
            async (container, token) =>
            {
                var tables = new List<ManifestTable>(plan.Included.Count);
                foreach (var table in plan.Included)
                {
                    token.ThrowIfCancellationRequested();
                    tables.Add(await ExportTableAsync(conn, container, table, tenantId, token).ConfigureAwait(false));
                }
                return tables;
            },
            tables => new BackupManifest(
                BackupManifest.FormatName, 1, tenantId, snapshotAt.ToUniversalTime(), AppVersion(),
                migrations, tables, plan.ExcludedGlobal),
            ct,
            secrets);

    /// <summary>
    /// Faylın yazılması: başlıq → AES-GCM parçaları → Brotli → konteyner (cədvəllər + manifest).
    /// Cədvəllər funksiya kimi ötürülür — testlər eyni yazıcını bazasız işlədir.
    /// </summary>
    internal static async Task<BackupManifest> WriteBackupFileAsync(
        string path, BackupFileHeader header, byte[] dataKey,
        Func<BackupContainerWriter, CancellationToken, Task<List<ManifestTable>>> writeTables,
        Func<IReadOnlyList<ManifestTable>, BackupManifest> manifestFor,
        CancellationToken ct,
        BackupSecrets? secrets = null)
    {
        BackupManifest manifest;
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            var headerHash = BackupFileFormat.WriteHeader(file, header);
            await using var encrypt = new ChunkEncryptingStream(
                file, dataKey, headerHash, Convert.FromBase64String(header.NoncePrefix), header.ChunkSize);
            await using (var brotli = new BrotliStream(encrypt, CompressionLevel.Optimal, leaveOpen: true))
            {
                var container = new BackupContainerWriter(brotli);
                var tables = await writeTables(container, ct).ConfigureAwait(false);
                manifest = manifestFor(tables);
                if (secrets is not null)
                {
                    using (var entry = container.OpenEntry(SecretsEntry))
                        entry.Write(JsonSerializer.SerializeToUtf8Bytes(secrets));
                    manifest = manifest with { SecretsEntry = SecretsEntry };
                }
                using (var entry = container.OpenEntry(ManifestEntry))
                    entry.Write(JsonSerializer.SerializeToUtf8Bytes(manifest));
                container.Finish();
            }
            encrypt.Complete();
            await file.FlushAsync(ct).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
        }
        return manifest;
    }

    /// <summary>Hazır CSV mətnini yazı kimi yazır (test və kiçik yazılar üçün) — sayım və həş ixracla eynidir.</summary>
    internal static ManifestTable WriteCsvEntry(BackupContainerWriter container, string table, IReadOnlyList<string> columns, string csv)
    {
        var counter = new CsvRecordCounter();
        counter.Feed(csv);
        var entry = container.OpenEntry($"tables/{table}.csv");
        using (entry) entry.Write(Encoding.UTF8.GetBytes(csv));
        return new ManifestTable(table, $"tables/{table}.csv", columns, "tenant_id",
            Math.Max(0, counter.Complete() - 1), entry.BytesWritten, entry.Sha256Hex);
    }

    private static async Task<ManifestTable> ExportTableAsync(
        NpgsqlConnection conn, BackupContainerWriter container, TableExport table, Guid tenantId, CancellationToken ct)
    {
        var counter = new CsvRecordCounter();
        var encoder = Encoding.UTF8.GetEncoder();
        var chars = new char[32 * 1024];
        var bytes = new byte[Encoding.UTF8.GetMaxByteCount(chars.Length)];

        var entry = container.OpenEntry(table.EntryName);
        using (entry)
        {
            using var reader = await conn.BeginTextExportAsync(table.CopySql(tenantId), ct).ConfigureAwait(false);
            int read;
            while ((read = await reader.ReadAsync(chars.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                counter.Feed(chars.AsSpan(0, read));
                var n = encoder.GetBytes(chars, 0, read, bytes, 0, flush: false);
                entry.Write(bytes, 0, n);
            }
            var tail = encoder.GetBytes(Array.Empty<char>(), 0, 0, bytes, 0, flush: true);
            if (tail > 0) entry.Write(bytes, 0, tail);
        }

        // Başlıq sətri yazı deyil.
        var rows = Math.Max(0, counter.Complete() - 1);
        return new ManifestTable(
            table.Table, table.EntryName, table.Columns,
            table.Filter == OwnerFilter.Direct ? "tenant_id" : $"{table.OwnerColumn} -> {table.ParentTable}.{table.ParentColumn}",
            rows, entry.BytesWritten, entry.Sha256Hex);
    }

    // ═══════════════════════════ yoxlama ═══════════════════════════

    public async Task<BackupVerification> VerifyAsync(
        TenantScope tenantScope, BackupRecord record, string recoveryPassword, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(record);
        if (record.TenantId != tenantScope.TenantId)
            throw new UnauthorizedAccessException("Nüsxə başqa şirkətə aiddir.");
        if (IsNeverWritten(record))
            throw new BackupException("Bu köhnə qeydin faylı heç vaxt yazılmayıb — yoxlanacaq məlumat yoxdur.");
        if (!File.Exists(record.StorageRef))
            throw new BackupException($"Nüsxə faylı bu kompüterdən tapılmadı: {record.StorageRef}");

        // Faylın öz başlığındakı açar (yarandığı andakı şifrə) və bazadakı cari açar (şifrə
        // dəyişibsə yeni şifrə) — hansı açılırsa. Hər ikisi EYNİ gizli açardır.
        var candidates = new List<ProtectedPrivateKey>();
        await using (var peek = File.OpenRead(record.StorageRef))
            candidates.Add(BackupFileFormat.ReadHeader(peek).Header.PrivateKey);
        var row = await LoadSettingsRowAsync(tenantScope, ct).ConfigureAwait(false);
        if (row is not null) candidates.Add(row.PrivateKey);

        var result = await Task.Run(() =>
        {
            foreach (var candidate in candidates)
            {
                RSA privateKey;
                try { privateKey = BackupKeyring.OpenPrivateKey(candidate, recoveryPassword); }
                catch (BackupWrongPasswordException) { continue; }
                using (privateKey)
                    return VerifyFile(record.StorageRef, dataKey: null, privateKey);
            }
            throw new BackupWrongPasswordException();
        }, ct).ConfigureAwait(false);

        var problems = result.Verification.Problems.ToList();
        var expected = record.Checksum.StartsWith("sha256:", StringComparison.Ordinal) ? record.Checksum[7..] : record.Checksum;
        if (!string.Equals(expected, result.FileSha256, StringComparison.OrdinalIgnoreCase))
            problems.Add("Faylın yoxlama cəmi qeyddəkindən fərqlidir — fayl dəyişdirilib.");
        return result.Verification with { Problems = problems };
    }

    /// <summary>
    /// Faylı sona qədər açır və manifestlə tutuşdurur. Açar: ya yaddaşdakı məlumat açarı
    /// (yaradılış anı), ya da gizli açar (şifrə ilə açılmış).
    /// </summary>
    internal static FileCheck VerifyFile(string path, byte[]? dataKey, RSA? privateKey)
    {
        using var file = File.OpenRead(path);
        using var hashing = new HashingReadStream(file);
        var (header, headerHash) = BackupFileFormat.ReadHeader(hashing);
        if (!string.Equals(header.Format, BackupFileHeader.FormatName, StringComparison.Ordinal))
            throw new BackupException("Bu fayl KompasOS ehtiyat nüsxəsi deyil.");

        var key = dataKey ?? BackupKeyring.UnwrapDataKey(
            privateKey ?? throw new ArgumentNullException(nameof(privateKey)),
            Convert.FromBase64String(header.WrappedDataKey));
        var problems = new List<string>();
        var seen = new Dictionary<string, (string Sha, long Rows)>(StringComparer.Ordinal);
        BackupManifest? manifest = null;
        var secretsSeen = false;
        try
        {
            using var decrypt = new ChunkDecryptingStream(
                hashing, key, headerHash, Convert.FromBase64String(header.NoncePrefix), header.ChunkSize);
            using var brotli = new BrotliStream(decrypt, CompressionMode.Decompress);
            var container = new BackupContainerReader(brotli);
            while (container.NextEntry() is { } entry)
            {
                if (entry.Name == ManifestEntry)
                {
                    using var ms = new MemoryStream();
                    entry.Content.CopyTo(ms);
                    manifest = JsonSerializer.Deserialize<BackupManifest>(ms.ToArray());
                    continue;
                }
                if (entry.Name == SecretsEntry)
                {
                    // Məzmun oxunub atılır — yoxlama pepper-i yaddaşda saxlamır.
                    entry.Content.CopyTo(Stream.Null);
                    secretsSeen = true;
                    continue;
                }
                seen[entry.Name] = HashEntry(entry.Content);
            }
            // Şifrəli axın SONA qədər oxunur: Brotli öz sonunda dayanır və «son parça»
            // bayrağını oxumaya bilər — onda kəsilmiş və ya sonuna yad məlumat əlavə olunmuş
            // fayl yoxlamadan keçərdi. Son parça gəlməsə ChunkDecryptingStream istisna atır.
            var sink = new byte[64 * 1024];
            while (decrypt.Read(sink, 0, sink.Length) > 0) { }
        }
        catch (InvalidDataException ex)
        {
            throw new BackupException("Nüsxənin sıxılmış məzmunu zədələnib: " + ex.Message);
        }
        finally
        {
            if (dataKey is null) CryptographicOperations.ZeroMemory(key);
        }

        if (manifest is null)
        {
            problems.Add("Manifest yoxdur — fayl natamamdır.");
            return new FileCheck(new BackupVerification(0, 0, header.CreatedAtUtc, problems), hashing.Sha256Hex(), hashing.BytesRead, null);
        }
        if (manifest.SecretsEntry is not null && !secretsSeen)
            problems.Add("Manifest pepper yazısını göstərir, faylda isə o yoxdur.");
        if (manifest.TenantId != header.TenantId)
            problems.Add("Manifestdəki şirkət başlıqdakından fərqlidir.");

        foreach (var table in manifest.Tables)
        {
            if (!seen.TryGetValue(table.Entry, out var actual))
            {
                problems.Add($"{table.Name}: cədvəl faylda yoxdur.");
                continue;
            }
            if (!string.Equals(actual.Sha, table.Sha256, StringComparison.Ordinal))
                problems.Add($"{table.Name}: yoxlama cəmi uyğun deyil.");
            if (actual.Rows != table.Rows)
                problems.Add($"{table.Name}: sətir sayı uyğun deyil ({actual.Rows} ≠ {table.Rows}).");
        }
        foreach (var extra in seen.Keys.Except(manifest.Tables.Select(t => t.Entry)))
            problems.Add($"{extra}: manifestdə olmayan yazı.");

        return new FileCheck(
            new BackupVerification(manifest.Tables.Count, manifest.Tables.Sum(t => t.Rows), manifest.SnapshotAtUtc, problems),
            hashing.Sha256Hex(), hashing.BytesRead, manifest);
    }

    private static (string Sha, long Rows) HashEntry(Stream content)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var counter = new CsvRecordCounter();
        var decoder = Encoding.UTF8.GetDecoder();
        var buffer = new byte[64 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
        int read;
        while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            var n = decoder.GetChars(buffer, 0, read, chars, 0, flush: false);
            counter.Feed(chars.AsSpan(0, n));
        }
        var rows = Math.Max(0, counter.Complete() - 1);
        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), rows);
    }

    // ═══════════════════════════ fayl vəziyyəti ═══════════════════════════

    public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(
        IReadOnlyList<BackupRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        var unknown = records.ToDictionary(r => r.Id, r => IsNeverWritten(r) ? BackupFileState.NeverWritten : BackupFileState.Missing);
        return WithTimeout<IReadOnlyDictionary<Guid, BackupFileState>>(() =>
        {
            var states = new Dictionary<Guid, BackupFileState>();
            foreach (var r in records)
            {
                if (IsNeverWritten(r)) { states[r.Id] = BackupFileState.NeverWritten; continue; }
                var info = new FileInfo(r.StorageRef);
                states[r.Id] = !info.Exists ? BackupFileState.Missing
                    : info.Length != r.SizeBytes ? BackupFileState.SizeMismatch
                    : BackupFileState.Present;
            }
            return states;
        }, unknown, ct);
    }

    internal static bool IsNeverWritten(BackupRecord record) =>
        record.StorageRef.StartsWith("pending://", StringComparison.OrdinalIgnoreCase);

    // ═══════════════════════════ saxlama ═══════════════════════════

    internal const string ListForRetentionSql = @"
        SELECT id, tenant_id, storage_ref, COALESCE(size_bytes, 0), checksum, backup_type, created_at
          FROM kompasos.backup_records
         WHERE tenant_id = @t
         ORDER BY created_at DESC";

    internal const string DeleteRecordSql = @"
        DELETE FROM kompasos.backup_records WHERE id = @id AND tenant_id = @t";

    /// <summary>
    /// Saxlama müddəti keçmiş nüsxələr silinir (fayl + sətir). Fayl YALNIZ <c>.kbak</c>
    /// uzantılıdırsa silinir — sətirdəki yol nə olursa olsun, proqram başqa fayla toxunmur.
    /// Uğursuzluq nüsxəni «uğursuz» etmir: nüsxə artıq yazılıb və yoxlanılıb.
    /// </summary>
    private async Task PruneExpiredAsync(TenantScope tenantScope, CancellationToken ct)
    {
        try
        {
            var retention = await RetentionDaysAsync(tenantScope, ct).ConfigureAwait(false);
            var minimum = await IntLimitAsync(tenantScope, SystemLimitKey.BackupMinRetentionDays, DefaultRetentionDays, ct).ConfigureAwait(false);
            var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

            var records = new List<BackupRecord>();
            await using (var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false))
            await using (var cmd = new NpgsqlCommand(ListForRetentionSql, session.Connection))
            {
                cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    records.Add(new BackupRecord(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt64(3), r.GetString(4),
                        SupabaseBackupCatalog.BackupTypeFromDb(r.GetString(5)), r.GetFieldValue<DateTimeOffset>(6), retention));
            }

            var expired = BackupSchedule.SelectExpired(records, DateOnly.FromDateTime(now.UtcDateTime), retention, minimum);
            var deletable = _driveCleaner is null
                ? expired
                : await ReleaseDriveCopiesAsync(expired, r => _driveCleaner.TryDeleteCopyAsync(tenantScope, r.Id, ct)).ConfigureAwait(false);
            if (deletable.Count < expired.Count)
                _log.LogWarning("BACKUP_PRUNE_DEFERRED tenant={Tenant} deferred={Count} — Drive nüsxəsi silinmədi, növbəti turda.",
                    tenantScope.TenantId, expired.Count - deletable.Count);

            foreach (var record in deletable)
            {
                if (!IsNeverWritten(record) && record.StorageRef.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
                    TryDelete(record.StorageRef);
                await using var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
                await using var del = new NpgsqlCommand(DeleteRecordSql, session.Connection);
                del.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = record.Id;
                del.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            if (deletable.Count > 0)
                _log.LogInformation("BACKUP_PRUNED tenant={Tenant} removed={Count}", tenantScope.TenantId, deletable.Count);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BACKUP_PRUNE_FAILED tenant={Tenant}", tenantScope.TenantId);
        }
    }

    /// <summary>
    /// Drive faylı silinə bilməyən (müvəqqəti xəta) nüsxələr bu turda SAXLANILIR. Lokal fayl və sətir
    /// əvvəl silinsəydi, Drive-dakı faylın kimliyi itərdi və o, kvotada əbədi «yetim» qalardı.
    /// </summary>
    internal static async Task<IReadOnlyList<BackupRecord>> ReleaseDriveCopiesAsync(
        IReadOnlyList<BackupRecord> expired, Func<BackupRecord, Task<bool>> release)
    {
        var deletable = new List<BackupRecord>(expired.Count);
        foreach (var record in expired)
            if (await release(record).ConfigureAwait(false)) deletable.Add(record);
        return deletable;
    }

    // ═══════════════════════════ köməkçilər ═══════════════════════════

    internal const string InsertRecordSql = @"
        INSERT INTO kompasos.backup_records
            (id, tenant_id, storage_ref, size_bytes, checksum, backup_type, retention_until)
        VALUES (@id, @t, @ref, @size, @checksum, @type, CURRENT_DATE + @days)";

    private async Task InsertRecordAsync(TenantScope scope, BackupRecord record, CancellationToken ct)
    {
        await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertRecordSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = record.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = record.TenantId;
        cmd.Parameters.Add("@ref", NpgsqlDbType.Text).Value = record.StorageRef;
        cmd.Parameters.Add("@size", NpgsqlDbType.Bigint).Value = record.SizeBytes;
        cmd.Parameters.Add("@checksum", NpgsqlDbType.Text).Value = record.Checksum;
        cmd.Parameters.Add("@type", NpgsqlDbType.Text).Value = SupabaseBackupCatalog.BackupTypeToDb(record.BackupType);
        cmd.Parameters.Add("@days", NpgsqlDbType.Integer).Value = record.RetentionDays;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task RecordOutcomeAsync(TenantScope scope, string? error, CancellationToken ct)
    {
        try
        {
            await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(error is null ? RecordSuccessSql : RecordFailureSql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
            if (error is not null) cmd.Parameters.Add("@error", NpgsqlDbType.Text).Value = error;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Nəticə sətri yazılmadısa əsas istisna (və ya uğur) itməsin — jurnal kifayətdir.
            _log.LogWarning(ex, "BACKUP_OUTCOME_NOT_RECORDED tenant={Tenant}", scope.TenantId);
        }
    }

    internal const string LatestSuccessSql = @"
        SELECT max(created_at) FROM kompasos.backup_records
         WHERE tenant_id = @t AND storage_ref NOT LIKE 'pending://%'";

    private static async Task<DateTimeOffset?> LatestSuccessAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(LatestSuccessSql, conn, tx);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is DateTime dt ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc))
            : value is DateTimeOffset dto ? dto : null;
    }

    internal const string TryLockSql = "SELECT pg_try_advisory_xact_lock(hashtextextended('kompasos-backup:' || @t::text, 0))";

    private static async Task<bool> TryLockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(TryLockSql, conn, tx);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private static async Task<IReadOnlyList<string>> MigrationsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var list = new List<string>();
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT filename FROM kompasos.schema_migrations ORDER BY filename", conn, tx);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(r.GetString(0));
        }
        catch (PostgresException px) when (px.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // Reyestrsiz köhnə quraşdırma — manifestdə boş siyahı, nüsxə dayanmır.
        }
        return list;
    }

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        return r.GetFieldValue<T>(0);
    }

    private sealed record SettingsRow(BackupSettings Settings, byte[] PublicKey, ProtectedPrivateKey PrivateKey);

    private async Task<SettingsRow?> LoadSettingsRowAsync(TenantScope tenantScope, CancellationToken ct)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot) return null;
        await using var session = await OpenAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectSettingsSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            var settings = new BackupSettings(
                r.GetGuid(0), r.GetString(1), r.GetString(4), r.GetFieldValue<DateTimeOffset>(5),
                r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8));
            return new SettingsRow(settings, r.GetFieldValue<byte[]>(2), ProtectedPrivateKey.FromJson(r.GetString(3)));
        }
        catch (PostgresException px) when (px.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // Səbəb gizlədilmir: «quraşdırılmayıb» demək operatoru səhv addıma yönəldərdi.
            // Ayrıca tip — ekran bu halda «Quraşdır»ı bağlayır (bax istisnanın şərhi).
            throw new BackupSchemaMissingException();
        }
    }

    private async Task<TenantScopedNpgsqlSession> OpenAsync(TenantScope scope, CancellationToken ct)
    {
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        return await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct) =>
        await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
        ?? throw new BackupException("Postgres bağlantısı konfiqurasiya olunmayıb — nüsxə alına bilmədi.");

    private async Task RequireWritableAsync(string folderPath, Guid tenantId, CancellationToken ct)
    {
        var probe = await ProbeFolderAsync(folderPath, tenantId, ct).ConfigureAwait(false);
        if (!probe.IsWritable) throw new BackupFolderUnavailableException(folderPath, probe.Problem ?? "naməlum səbəb");
    }

    /// <summary>
    /// Yarımçıq qalmış <c>*.kbak.partial</c> fayllarını silir. YALNIZ şirkətin advisory kilidi
    /// alınandan SONRA çağırılır — əks halda başqa kompüterin davam edən yazısını silərdi.
    /// Canlı yoxlama (2026-09-28): dayandırılmış proses qovluqda 0 baytlıq `.partial` qoydu və
    /// heç bir yol onu təmizləmirdi. Silmə alınmasa nüsxə dayanmır — yalnız jurnal.
    /// </summary>
    internal void RemoveStalePartials(string tenantFolder)
    {
        if (!Directory.Exists(tenantFolder)) return;
        foreach (var partial in Directory.EnumerateFiles(tenantFolder, "*" + FileExtension + PartialSuffix))
        {
            try
            {
                File.Delete(partial);
                _log.LogInformation("BACKUP_STALE_PARTIAL_REMOVED file={File}", Path.GetFileName(partial));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "BACKUP_STALE_PARTIAL_NOT_REMOVED file={File}", Path.GetFileName(partial));
            }
        }
    }

    internal static string TenantFolder(string folderPath, Guid tenantId) =>
        Path.Combine(folderPath, tenantId.ToString("N"));

    /// <summary>Qovluq yaradılır (lazımsa) və içinə sınaq faylı yazılıb silinir.</summary>
    internal static BackupFolderProbe Probe(string folderPath, Guid tenantId)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return new BackupFolderProbe(false, "qovluq seçilməyib");
        if (!Path.IsPathFullyQualified(folderPath))
            return new BackupFolderProbe(false, "qovluq tam yol olmalıdır (məs. D:\\Nüsxələr və ya \\\\server\\paylaşım)");
        try
        {
            var dir = Directory.CreateDirectory(TenantFolder(folderPath, tenantId));
            var probe = Path.Combine(dir.FullName, $".kompasos-probe-{Guid.NewGuid():N}");
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                fs.WriteByte(1);
            return new BackupFolderProbe(true, null);
        }
        catch (UnauthorizedAccessException)
        {
            return new BackupFolderProbe(false, "bu kompüterin həmin qovluğa yazma icazəsi yoxdur");
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            return new BackupFolderProbe(false, "qovluq əlçatan deyil — " + ex.Message);
        }
    }

    private static async Task<T> WithTimeout<T>(Func<T> work, T onTimeout, CancellationToken ct)
    {
        var task = Task.Run(work, ct);
        var finished = await Task.WhenAny(task, Task.Delay(ProbeTimeout, ct)).ConfigureAwait(false);
        return finished == task ? await task.ConfigureAwait(false) : onTimeout;
    }

    private static void RequireTenant(TenantScope scope)
    {
        if (scope.IsRoot)
            throw new InvalidOperationException("Ehtiyat nüsxə konkret şirkət üçündür — Root kontekstində işləmir.");
    }

    private async Task<int> DumpTimeoutSecondsAsync(TenantScope scope, CancellationToken ct)
    {
        var value = await IntLimitAsync(scope, SystemLimitKey.BackupDumpTimeoutSeconds, DefaultDumpTimeoutSeconds, ct).ConfigureAwait(false);
        return value is >= 60 and <= 86400 ? value : DefaultDumpTimeoutSeconds;
    }

    private async Task<int> RetentionDaysAsync(TenantScope scope, CancellationToken ct)
    {
        var value = await IntLimitAsync(scope, SystemLimitKey.BackupRetentionDays, DefaultRetentionDays, ct).ConfigureAwait(false);
        return value is > 0 and <= 3650 ? value : DefaultRetentionDays;
    }

    private async Task<int> IntLimitAsync(TenantScope scope, SystemLimitKey key, int fallback, CancellationToken ct)
    {
        if (_limits is null) return fallback;
        try { return await _limits.GetIntAsync(scope, key, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "BACKUP_LIMIT_FALLBACK key={Key}", key);
            return fallback;
        }
    }

    private static string AppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(TenantBackupService).Assembly;
        return asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
               ?? asm.GetName().Version?.ToString() ?? "?";
    }

    private static string Describe(Exception ex) => ex switch
    {
        BackupException be => be.Message,
        PostgresException px => $"Baza xətası {px.SqlState}: {px.MessageText}",
        IOException io => "Fayl yazılmadı: " + io.Message,
        UnauthorizedAccessException => "Qovluğa yazma icazəsi yoxdur.",
        _ => ex.GetType().Name + ": " + ex.Message,
    };

    private void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { _log.LogWarning(ex, "BACKUP_FILE_DELETE_FAILED path={Path}", path); }
    }

    /// <summary>Oxuyarkən SHA-256 və bayt sayı hesablayan axın.</summary>
    private sealed class HashingReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public HashingReadStream(Stream inner) => _inner = inner;
        public long BytesRead { get; private set; }

        public string Sha256Hex()
        {
            // Qalıq (oxunmamış) bayt varsa o da həşə daxil olsun — faylın TAM həşi.
            var buffer = new byte[64 * 1024];
            int n;
            while ((n = Read(buffer, 0, buffer.Length)) > 0) { }
            return Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = _inner.Read(buffer, offset, count);
            if (n > 0) { _hash.AppendData(buffer, offset, n); BytesRead += n; }
            return n;
        }

        public override int ReadByte()
        {
            var b = _inner.ReadByte();
            if (b >= 0) { _hash.AppendData(new[] { (byte)b }); BytesRead++; }
            return b;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _hash.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Faylın yoxlama nəticəsi + faylın öz həşi və ölçüsü.</summary>
internal sealed record FileCheck(BackupVerification Verification, string FileSha256, long FileSize, BackupManifest? Manifest);

/// <summary>
/// Nüsxəyə yazılan gizli dəyərlər — parol/PIN hash pepper-i. <c>null</c> ilə <c>""</c> fərqi
/// qorunur (<c>HashPepperPrevious = ""</c> «pepper-siz dövrün hash-ları» deməkdir).
/// <para>
/// <c>ToString</c> qəsdən gizlədilir — record-un avtomatik mətni dəyəri jurnala çıxarardı.
/// </para>
/// </summary>
/// <param name="SecretKey">
/// Bazadakı şifrəli sirləri (üz etalonu, Telegram, SMTP, Drive, 1C) açan açar, Base64. Onsuz yeni
/// kompüterdə bərpa olunmuş bazanın bu sirləri açılmazdı. 2026-09-28-dən əvvəlki nüsxələrdə yoxdur.
/// </param>
internal sealed record BackupSecrets(
    [property: JsonPropertyName("hashPepper")] string? HashPepper,
    [property: JsonPropertyName("hashPepperPrevious")] string? HashPepperPrevious,
    [property: JsonPropertyName("secretKey")] string? SecretKey = null)
{
    public override string ToString() => "BackupSecrets(gizli)";
}

/// <summary>Nüsxənin daxili manifesti — hansı cədvəl, necə süzülüb, neçə sətir, hansı həş.</summary>
public sealed record BackupManifest(
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("tenantId")] Guid TenantId,
    [property: JsonPropertyName("snapshotAtUtc")] DateTimeOffset SnapshotAtUtc,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("migrations")] IReadOnlyList<string> Migrations,
    [property: JsonPropertyName("tables")] IReadOnlyList<ManifestTable> Tables,
    [property: JsonPropertyName("excludedGlobalTables")] IReadOnlyList<string> ExcludedGlobalTables,
    [property: JsonPropertyName("secretsEntry")] string? SecretsEntry = null)
{
    public const string FormatName = "kompasos-backup-manifest";
}

public sealed record ManifestTable(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("entry")] string Entry,
    [property: JsonPropertyName("columns")] IReadOnlyList<string> Columns,
    [property: JsonPropertyName("filter")] string Filter,
    [property: JsonPropertyName("rows")] long Rows,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("sha256")] string Sha256);
