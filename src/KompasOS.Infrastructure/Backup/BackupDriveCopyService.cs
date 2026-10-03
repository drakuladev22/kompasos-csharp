using System.Net.Http;
using System.Security.Cryptography;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Backup;

/// <summary>Saxlamada nüsxənin Drive faylını silmək — <see cref="TenantBackupService"/> üçün.</summary>
public interface IBackupDriveCopyCleaner
{
    /// <returns><c>true</c> — lokal silməyə davam et; <c>false</c> — müvəqqəti xəta, nüsxə bu turda qalır.</returns>
    Task<bool> TryDeleteCopyAsync(TenantScope scope, Guid recordId, CancellationToken ct);
}

/// <summary>
/// Ehtiyat nüsxənin Google Drive-a ikinci nüsxəsi (spec 2026-10-03, §6).
/// <para>
/// <b>Lokal nüsxə Drive-dan asılı deyil:</b> yükləmə xətası istisna deyil — nüsxənin sətrinə
/// yazılır və növbəti turda təkrar cəhd olunur. Ekran səbəbi sətirdə, gecikmə uzansa bildiriş görür.
/// </para>
/// </summary>
public sealed class BackupDriveCopyService : IBackupDriveCopy, IBackupDriveCopyCleaner
{
    private const string MimeType = "application/octet-stream";

    private readonly IBackupDriveCopyStore _store;
    private readonly IBackupDriveClientFactory _clients;
    private readonly IServerClock _clock;
    private readonly ILogger<BackupDriveCopyService> _log;

    public BackupDriveCopyService(
        IBackupDriveCopyStore store, IBackupDriveClientFactory clients, IServerClock clock, ILogger<BackupDriveCopyService> log)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        var settings = await _store.ReadSettingsAsync(tenantScope, ct).ConfigureAwait(false);
        if (settings is null) return new BackupDriveStatus(BackupDriveAvailability.MigrationMissing, false, null);
        var (availability, email) = await _clients.ProbeAsync(tenantScope, ct).ConfigureAwait(false);
        return new BackupDriveStatus(availability, settings.Enabled, email);
    }

    public async Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default)
    {
        var rows = await _store.ReadRecordsAsync(tenantScope, recordIds, ct).ConfigureAwait(false);
        return rows.ToDictionary(
            r => r.Id,
            r => new BackupDriveRecordState(
                r.Id, BackupDrivePolicy.StateFor(r.Enabled, r.Since, r.CreatedAt, r.FileId), r.UploadedAt, r.LastError));
    }

    public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default) =>
        _store.SetEnabledAsync(tenantScope, enabled, ct);

    public async Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        var tried = new List<Guid>();
        int uploaded = 0, failed = 0;

        for (var i = 0; i < BackupDrivePolicy.MaxUploadsPerTour; i++)
        {
            var claim = await _store.TryClaimNextAsync(tenantScope, Environment.MachineName, tried, ct).ConfigureAwait(false);
            if (claim is null) break;
            tried.Add(claim.RecordId);

            var outcome = await UploadOneAsync(tenantScope, claim, ct).ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case UploadKind.Uploaded:
                    uploaded++;
                    break;

                case UploadKind.NotHere:
                    // Bu kompüter edə bilmir (fayl başqa kompüterin qovluğunda, OAuth klienti burada
                    // yoxdur) — bu, Drive xətası DEYİL. Götürmə səbəb YAZILMADAN buraxılır: əks halda
                    // hər 15 dəqiqədən bir kassa kompüteri serverin yazdığı əsl səbəbi («kvota dolub»)
                    // «fayl görünmür» ilə əvəz edərdi (final review #5).
                    await _store.ReleaseAsync(tenantScope, claim.RecordId, ct).ConfigureAwait(false);
                    break;

                default:
                    failed++;
                    _log.LogWarning("BACKUP_DRIVE_UPLOAD_FAILED tenant={Tenant} record={Record} reason={Reason}",
                        tenantScope.TenantId, claim.RecordId, outcome.Reason);
                    await _store.ReleaseWithErrorAsync(tenantScope, claim.RecordId, outcome.Reason!, ct).ConfigureAwait(false);
                    break;
            }
        }

        var summary = await _store.ReadSummaryAsync(tenantScope, ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var overdue = summary is not null
                      && BackupDrivePolicy.IsOverdue(summary.NewestUploadedCreatedAt, summary.OldestPendingCreatedAt, now)
            ? new BackupDriveOverdue(summary.OldestPendingCreatedAt!.Value, summary.LastError)
            : null;
        return new BackupDriveTourResult(uploaded, failed, overdue);
    }

    /// <summary>
    /// «Drive bağlantısı yoxdur» — şirkət səviyyəli səbəb. Mətn qəsdən geniş yazılıb: bağlantı
    /// ümumiyyətlə qoşulmaya, kvotası dolmuş (<c>QUOTA_EXCEEDED</c>) və ya razılığı geri alınmış ola
    /// bilər — hamısında aktiv bağlantı yoxdur, düzəliş isə eyni yerdədir.
    /// </summary>
    internal const string NoConnectionReason =
        "Şirkətin işlək Google Drive bağlantısı yoxdur (qoşulmayıb, kvota dolub və ya razılıq geri alınıb) — «Drive» bölməsinə baxın.";

    private enum UploadKind { Uploaded, NotHere, Failed }

    private readonly record struct UploadOutcome(UploadKind Kind, string? Reason = null)
    {
        public static UploadOutcome Done => new(UploadKind.Uploaded);
        public static UploadOutcome NotHere => new(UploadKind.NotHere);
        public static UploadOutcome Fail(string reason) => new(UploadKind.Failed, reason);
    }

    /// <summary>
    /// Bir nüsxənin yüklənməsi. <b>TAMDIR</b> (final review #1): çağıranın ləğvindən başqa HƏR
    /// istisna səbəbə çevrilir — əks halda götürmə 30 dəqiqə ilişib qalar, səbəb sətrə yazılmaz və
    /// gecikmə bildirişi heç hesablanmazdı (məs. bu kompüter Drive tokenini aça bilmir).
    /// </summary>
    private async Task<UploadOutcome> UploadOneAsync(TenantScope scope, BackupDriveClaim claim, CancellationToken ct)
    {
        // Fayl başqa kompüterin diskində ola bilər — bu kompüter Drive-a ümumiyyətlə müraciət etmir.
        if (!File.Exists(claim.StorageRef)) return UploadOutcome.NotHere;

        try
        {
            // OAuth klienti kompüter başınadır (DPAPI) — burada yoxdursa başqa kompüter yükləyə bilər.
            var (availability, _) = await _clients.ProbeAsync(scope, ct).ConfigureAwait(false);
            if (availability == BackupDriveAvailability.NotConfigured) return UploadOutcome.NotHere;

            using var lease = await _clients.ForActiveAsync(scope, ct).ConfigureAwait(false);
            if (lease is null) return UploadOutcome.Fail(NoConnectionReason);

            var folder = await lease.Api.EnsureFolderAsync(BackupDrivePolicy.FolderName, lease.RootFolderId, ct).ConfigureAwait(false);
            var localMd5 = await Md5Async(claim.StorageRef, ct).ConfigureAwait(false);

            DriveUploadResult result;
            await using (var file = OpenRead(claim.StorageRef))
            {
                result = await lease.Api.UploadFileResumableAsync(
                    Path.GetFileName(claim.StorageRef), file, file.Length, folder, MimeType, ct).ConfigureAwait(false);
            }

            if (!string.Equals(result.Md5Checksum, localMd5, StringComparison.OrdinalIgnoreCase))
            {
                // Zədəli nüsxə Drive-da QALMAMALIDIR: bərpa vaxtı «Drive-da var» deyib açılmayan fayl
                // nüsxənin olmamasından pisdir.
                await TryDeleteQuietlyAsync(lease.Api, result.FileId, ct).ConfigureAwait(false);
                return UploadOutcome.Fail("Drive-dakı nüsxə yoxlamadan keçmədi (MD5 uyğun deyil) — növbəti turda yenidən yüklənəcək.");
            }

            await _store.MarkUploadedAsync(scope, claim.RecordId, result.FileId, lease.ConnectionId, ct).ConfigureAwait(false);
            _log.LogInformation("BACKUP_DRIVE_UPLOADED tenant={Tenant} record={Record} file_id={FileId}",
                scope.TenantId, claim.RecordId, result.FileId);
            return UploadOutcome.Done;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (DriveConsentRevokedException)
        {
            return UploadOutcome.Fail("Google razılığı geri alınıb — «Drive» bölməsində hesabı yenidən qoşun.");
        }
        catch (DriveQuotaExceededException)
        {
            return UploadOutcome.Fail("Google Drive-da yer qalmayıb (kvota dolub).");
        }
        catch (StorageException ex)
        {
            return UploadOutcome.Fail(ex.Message);
        }
        catch (HttpRequestException)
        {
            return UploadOutcome.Fail("Şəbəkə xətası — Google Drive-a qoşulmaq alınmadı.");
        }
        catch (OperationCanceledException)
        {
            // Çağıranın ləğvi deyil (yuxarıdakı filtr) — sorğunun vaxt həddi, məs. token yenilənməsi.
            return UploadOutcome.Fail("Google Drive vaxt həddində cavab vermədi — növbəti turda təkrar cəhd olunacaq.");
        }
        catch (IOException ex)
        {
            return UploadOutcome.Fail("Fayl oxunmadı: " + ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            return UploadOutcome.Fail("Fayla oxuma icazəsi yoxdur.");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "BACKUP_DRIVE_UPLOAD_UNEXPECTED tenant={Tenant} record={Record}", scope.TenantId, claim.RecordId);
            return UploadOutcome.Fail($"Gözlənilməz xəta ({ex.GetType().Name}) — kompüterin jurnalına baxın.");
        }
    }

    public async Task<bool> TryDeleteCopyAsync(TenantScope scope, Guid recordId, CancellationToken ct)
    {
        try
        {
            var reference = await _store.ReadDriveRefAsync(scope, recordId, ct).ConfigureAwait(false);
            if (reference is null) return true;

            using var lease = reference.ConnectionId is Guid connection
                ? await _clients.ForConnectionAsync(scope, connection, ct).ConfigureAwait(false)
                : null;
            if (lease is null)
            {
                LogOrphan(scope, recordId, reference.FileId, "bağlantı tapılmadı və ya ləğv olunub");
                return true;
            }

            await lease.Api.DeleteFileAsync(reference.FileId, ct).ConfigureAwait(false);
            return true;
        }
        catch (DriveConsentRevokedException)
        {
            LogOrphan(scope, recordId, null, "Google razılığı geri alınıb");
            return true;
        }
        catch (DriveApiException ex) when (ex.StatusCode is 401 or 403 or 404)
        {
            LogOrphan(scope, recordId, null, $"HTTP {ex.StatusCode}");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // HƏR digər xəta (şəbəkə, baza, bu kompüterdə açılmayan token) yalnız BU nüsxəni növbəti
            // tura saxlayır. İstisna yuxarı qalxsaydı bütün saxlama dayanardı və lokal qovluq hər gecə
            // böyüyərdi (final review #2).
            _log.LogWarning(ex, "BACKUP_DRIVE_DELETE_DEFERRED tenant={Tenant} record={Record}", scope.TenantId, recordId);
            return false;
        }
    }

    private void LogOrphan(TenantScope scope, Guid recordId, string? fileId, string reason) =>
        _log.LogWarning("BACKUP_DRIVE_ORPHAN tenant={Tenant} record={Record} file_id={FileId} reason={Reason} — Drive-da fayl qala bilər.",
            scope.TenantId, recordId, fileId, reason);

    private async Task TryDeleteQuietlyAsync(IDriveApi api, string fileId, CancellationToken ct)
    {
        try { await api.DeleteFileAsync(fileId, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_CORRUPT_COPY_NOT_DELETED file_id={FileId}", fileId);
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

#pragma warning disable CA5351 // MD5 təhlükəsizlik üçün DEYİL: Drive-ın `md5Checksum`-u ilə bütövlük müqayisəsidir
    private static async Task<string> Md5Async(string path, CancellationToken ct)
    {
        await using var file = OpenRead(path);
        return Convert.ToHexString(await MD5.HashDataAsync(file, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
#pragma warning restore CA5351
}
