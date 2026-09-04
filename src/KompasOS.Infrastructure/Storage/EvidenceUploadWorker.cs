using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Python `storage/upload_queue.py::EvidenceUploadWorker` portu — növbəni boşaldan işçi.
/// <b>Sap/taymer yaratmır</b> — planlaşdırma <see cref="EvidenceUploadDrainService"/>-in işidir,
/// yəni bu sinif testdə deterministik olaraq bir dövrə işlədilə bilir.
///
/// <para>
/// <b>FAIL-SILENT QADAĞASI:</b> heç bir uğursuzluq udulmur. Hər yol ayrıca son vəziyyətə gedir:
/// <list type="bullet">
/// <item>şəbəkə/kvota → <c>FAILED</c> + backoff (gözləməklə keçir);</item>
/// <item>yararsız fayl / deşifrə xətası → <c>REJECTED</c> (gözləmək nəticəni dəyişmir);</item>
/// <item>sahib sətrinə yazı uğursuz → <c>link_pending</c> (fayl Drive-da, YALNIZ yazı təkrarlanır).</item>
/// </list>
/// Hər üçü <see cref="UploadRunReport"/>-da AYRI sayılır və jurnala düşür.
/// </para>
/// </summary>
public sealed class EvidenceUploadWorker
{
    private readonly IEvidenceUploadQueue _queue;
    private readonly IDriveProviderFactory _factory;
    private readonly IUploadOwnerLinkWriter? _linkWriter;
    private readonly TenantScope _scope;
    private readonly Guid _tenantId;
    private readonly ILogger<EvidenceUploadWorker> _log;
    private readonly int _batchSize;

    public EvidenceUploadWorker(
        IEvidenceUploadQueue queue,
        IDriveProviderFactory factory,
        TenantScope scope,
        Guid tenantId,
        ILogger<EvidenceUploadWorker> log,
        IUploadOwnerLinkWriter? linkWriter = null,
        int batchSize = 20)
    {
        _queue = queue;
        _factory = factory;
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _tenantId = tenantId;
        _log = log;
        _linkWriter = linkWriter;
        _batchSize = batchSize > 0 ? batchSize : 20;
    }

    public async Task<UploadRunReport> RunOnceAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var report = new UploadRunReport();

        // ƏVVƏLCƏ BAĞLANTI BORCU: faylı Drive-da olan, lakin sahib sətrinə istinadı yazılmamış
        // elementlər. Yükləmədən ƏVVƏL gəlir, çünki bu addım ŞƏBƏKƏYƏ ÇIXMIR — yalnız bazaya
        // yazır — və uzun yükləmə paketinin arxasında növbəyə düşməməlidir. Aktiv Drive
        // bağlantısı da TƏLƏB OLUNMUR: tokeni bitmiş mağazada belə sübut-cərimə bağlantısı
        // tamamlanır.
        await RetryPendingLinksAsync(report, nowUtc, ct).ConfigureAwait(false);

        // CLAIM: element seçilən anda `PROCESSING` olur — paralel ikinci işçi eyni şəkli
        // Drive-a təkrar yükləyə bilmir.
        var items = await _queue.ClaimPendingAsync(nowUtc, _batchSize, ct).ConfigureAwait(false);
        if (items.Count == 0) return report;

        IEvidenceStorageProvider provider;
        try
        {
            provider = await _factory.GetActiveAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Ləğv claim-i geri qaytarır — şəkillər köhnəlmə müddəti boyu «görünməz» qalmasın.
            await ReleaseQuietlyAsync(items, nowUtc).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            // Aktiv bağlantı yoxdur / token problemi. HEÇ BİR yükləmə cəhd edilmədi, ona görə
            // claim DƏRHAL geri qaytarılır.
            report.SkippedNoConnection = true;
            report.Errors.Add($"aktiv Drive bağlantısı yoxdur: {ex.Message}");
            await _queue.ReleaseAsync(ToIds(items), nowUtc, ct).ConfigureAwait(false);
            _log.LogWarning(ex, "EVIDENCE_UPLOAD_NO_CONNECTION items={Count}", items.Count);
            return report;
        }

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            report.Attempted++;

            StorageReference reference;
            try
            {
                var bytes = await _queue.ReadPlaintextAsync(item, ct).ConfigureAwait(false);
                reference = await provider
                    .UploadAsync(bytes, item.FileName, item.StoreId, item.TakenAtUtc, item.OwnerType, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is CryptographicException or System.IO.InvalidDataException)
            {
                // Açar dəyişib/itib — GÖZLƏMƏK NƏTİCƏNİ DƏYİŞMİR. `MarkFailed`-in backoff-u
                // məhz `MarkRejected`-in qarşısını almaq üçün icad olunduğu «sonsuz dövrə»
                // problemini yaradardı. Spool faylı SİLİNMİR: açar bərpa olunanda admin
                // `RequeueRejectedAsync` ilə yenidən cəhd edə bilər — sübut İTMİR, gözləyir.
                report.Rejected++;
                report.Errors.Add($"{item.OwnerType}:{item.OwnerId}: {ex.Message}");
                await _queue.MarkRejectedAsync(item.Id, ex.Message, nowUtc, ct).ConfigureAwait(false);
                continue;
            }
            catch (EvidenceValidationException ex)
            {
                // Fayl yararsızdır — şəbəkə/kvota problemi DEYİL. Bura yalnız köhnə növbə
                // sətirləri və həddin sonradan aşağı salındığı hallar düşür: yeni element artıq
                // `EnqueueAsync`-dan keçmir.
                report.Rejected++;
                report.Errors.Add($"{item.OwnerType}:{item.OwnerId}: {ex.Message}");
                await _queue.MarkRejectedAsync(item.Id, ex.Message, nowUtc, ct).ConfigureAwait(false);
                continue;
            }
            catch (Exception ex)
            {
                // Bir şəklin nasazlığı NÖVBƏNİ DAYANDIRMAMALIDIR — növbəti element cəhd edilir.
                report.Failed++;
                report.Errors.Add($"{item.OwnerType}:{item.OwnerId}: {ex.Message}");
                await _queue.MarkFailedAsync(item.Id, ex.Message, nowUtc, ct).ConfigureAwait(false);
                continue;
            }

            await _queue.MarkUploadedAsync(item.Id, reference, nowUtc, true, ct).ConfigureAwait(false);
            report.Uploaded++;
            await WriteLinkAsync(item, reference, report, nowUtc, ct).ConfigureAwait(false);
        }

        _log.LogInformation(
            "EVIDENCE_UPLOAD_RUN attempted={Attempted} uploaded={Uploaded} failed={Failed} rejected={Rejected} " +
            "links_written={LinksWritten} links_pending={LinksPending}",
            report.Attempted, report.Uploaded, report.Failed, report.Rejected,
            report.LinksWritten, report.LinksPending);
        return report;
    }

    /// <summary>
    /// Sahib sətrinə istinadı yazır. Qaytarır: alındımı.
    /// <para>
    /// <b>Niyə xəta udulmur:</b> əvvəlki (Python) davranışda geri-çağırışın istisnası YALNIZ
    /// loglanırdı və element artıq <c>UPLOADED</c> olduğu üçün BİR DAHA heç bir dövrəyə
    /// düşmürdü — şəkil Drive-da, cərimə sətri isə SÜBUTSUZ qalırdı. 72 saatlıq etiraz
    /// pəncərəsində cərimənin yeganə əsaslandırması məhz odur.
    /// </para>
    /// </summary>
    private async Task<bool> WriteLinkAsync(
        PendingUpload item, StorageReference reference, UploadRunReport report,
        DateTimeOffset nowUtc, CancellationToken ct)
    {
        // Yazan port təyin edilməyibsə (diaqnostika/test quraşdırması) BORC DA YARANMIR:
        // yazılacaq yer yoxdur.
        if (_linkWriter is null) return true;

        try
        {
            await _linkWriter
                .WriteAsync(_scope, _tenantId, item.OwnerType, item.OwnerId, reference, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            report.LinksPending++;
            report.Errors.Add($"{item.OwnerType}:{item.OwnerId}: {ex.Message}");
            await _queue.MarkLinkPendingAsync(item.Id, ex.Message, nowUtc, ct).ConfigureAwait(false);
            return false;
        }

        report.LinksWritten++;
        await _queue.MarkLinkWrittenAsync(item.Id, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Yüklənmiş, lakin sahib sətrinə yazılmamış istinadları TƏKRARLAYIR. İstinad növbə
    /// sətrindən BƏRPA edilir (<c>drive_file_id</c> + <c>connection_id</c>) — fayl Drive-dadır,
    /// yəni burada HEÇ BİR YÜKLƏMƏ yoxdur.
    /// </summary>
    private async Task RetryPendingLinksAsync(UploadRunReport report, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var pending = await _queue.ClaimPendingLinksAsync(nowUtc, _batchSize, ct).ConfigureAwait(false);
        foreach (var item in pending)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(item.DriveFileId)
                || !Guid.TryParse(item.ConnectionId, out var connectionId))
            {
                // BƏRPA MÜMKÜN DEYİL: `MarkUploadedAsync` hər ikisini YAZIR, yəni bura yalnız
                // sətir kənardan dəyişdirildikdə düşmək olar. Bayraq DÜŞÜRÜLÜR ki, sonsuz dövrə
                // yaranmasın; hadisə isə sahib ID-si ilə jurnala düşür — operator əl ilə
                // bağlaya bilsin deyə.
                _log.LogError(
                    "EVIDENCE_LINK_UNRECOVERABLE entry_id={EntryId} owner_type={OwnerType} owner_id={OwnerId} " +
                    "reason=növbə-sətrində-Drive-istinadı-yoxdur",
                    item.Id, item.OwnerType, item.OwnerId);
                report.Errors.Add($"{item.OwnerType}:{item.OwnerId}: növbə sətrində Drive istinadı yoxdur");
                await _queue.MarkLinkWrittenAsync(item.Id, ct).ConfigureAwait(false);
                continue;
            }

            var reference = StorageReference.Drive(item.DriveFileId!, connectionId);
            await WriteLinkAsync(item, reference, report, nowUtc, ct).ConfigureAwait(false);
        }
    }

    private async Task ReleaseQuietlyAsync(IReadOnlyList<PendingUpload> items, DateTimeOffset nowUtc)
    {
        try
        {
            await _queue.ReleaseAsync(ToIds(items), nowUtc, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Ləğv yolunda ikinci istisna orijinal `OperationCanceledException`-i gizlətməməlidir,
            // lakin sükutla da udulmur — element köhnəlmə müddətindən sonra onsuz da azad olur.
            _log.LogWarning(ex, "EVIDENCE_CLAIM_RELEASE_FAILED items={Count}", items.Count);
        }
    }

    private static IReadOnlyList<string> ToIds(IReadOnlyList<PendingUpload> items)
    {
        var ids = new List<string>(items.Count);
        foreach (var item in items) ids.Add(item.Id);
        return ids;
    }
}
