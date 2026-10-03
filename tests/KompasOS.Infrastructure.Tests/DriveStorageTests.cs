using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Google Drive inteqrasiyasının regressiya testləri — <b>real Drive OLMADAN</b>.
/// Hər şey <see cref="FakeDriveApi"/> üzərində işləyir: qovluq həlli, növbə davranışı,
/// kvota həddi və — ən vacibi — uğursuzluğun UDULMAMASI.
/// </summary>
// Növbə `SupportedOSPlatform("windows")`-dır (spool şifrələməsi DPAPI-yə söykənir);
// test host-u onsuz da win-x64.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DriveStorageTests : IDisposable
{
    private readonly string _workDir;

    public DriveStorageTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "kompasos-drive-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    // ============================ qovluq həlli ============================ //

    [Fact]
    public async Task FolderResolver_creates_store_and_month_folders_lazily()
    {
        var api = new FakeDriveApi();
        var resolver = NewResolver(api, out var connectionId);
        var storeId = Guid.NewGuid();

        var folder = await resolver.ResolveAsync(
            storeId, "Yataş Babək", new DateTimeOffset(2026, 3, 14, 10, 0, 0, TimeSpan.Zero));

        Assert.Equal("KompasOS/Yataş Babək/2026-03", api.PathOf(folder));
        // `Assert.NotNull(Guid)` heç nə yoxlamırdı (dəyər tipi heç vaxt null olmur) — xUnit2002.
        // Əsl niyyət: resolver REAL bağlantı id-si ilə qurulub.
        Assert.NotEqual(Guid.Empty, connectionId);
    }

    [Fact]
    public async Task FolderResolver_uses_cache_and_does_not_re_query_drive()
    {
        var api = new FakeDriveApi();
        var resolver = NewResolver(api, out _);
        var storeId = Guid.NewGuid();
        var moment = new DateTimeOffset(2026, 3, 14, 10, 0, 0, TimeSpan.Zero);

        var first = await resolver.ResolveAsync(storeId, "Mağaza A", moment);
        var callsAfterFirst = api.EnsureFolderCalls;
        var second = await resolver.ResolveAsync(storeId, "Mağaza A", moment);

        Assert.Equal(first, second);
        // Keş vurdu — Drive-a İKİNCİ sorğu getmədi.
        Assert.Equal(callsAfterFirst, api.EnsureFolderCalls);
    }

    [Fact]
    public async Task FolderResolver_rotates_monthly_without_any_cron()
    {
        var api = new FakeDriveApi();
        var resolver = NewResolver(api, out _);
        var storeId = Guid.NewGuid();

        var march = await resolver.ResolveAsync(storeId, "Mağaza A", new DateTimeOffset(2026, 3, 31, 23, 0, 0, TimeSpan.Zero));
        var april = await resolver.ResolveAsync(storeId, "Mağaza A", new DateTimeOffset(2026, 4, 1, 1, 0, 0, TimeSpan.Zero));

        // Ay dəyişəndə axtarış açarı da dəyişir — «arxivlə» əməliyyatı olmadan.
        Assert.NotEqual(march, april);
        Assert.EndsWith("/2026-04", api.PathOf(april), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FolderResolver_prewarm_survives_one_failing_store()
    {
        var api = new FakeDriveApi();
        var badStore = Guid.NewGuid();
        api.FailFolderNamed = "Xarab Mağaza";
        var resolver = NewResolver(api, out _);

        var created = await resolver.PrewarmAsync(
            new[] { (badStore, "Xarab Mağaza"), (Guid.NewGuid(), "Sağlam Mağaza") },
            DateTimeOffset.UtcNow);

        // Bir mağazanın nasazlığı digərini DAYANDIRMIR.
        Assert.Equal(1, created);
    }

    [Fact]
    public void SanitizeFolderName_keeps_azerbaijani_letters()
    {
        Assert.Equal("Yataş Babək", DriveFolderNaming.SanitizeFolderName("Yataş Babək"));
        // Ayırıcı BOŞLUQLA ƏVƏZ EDİLMİR, sadəcə atılır — Python davranışının birebiri.
        Assert.Equal("Mağaza1", DriveFolderNaming.SanitizeFolderName("Mağaza/1"));
        Assert.Equal("Adsız Mağaza", DriveFolderNaming.SanitizeFolderName("   "));
    }

    // ============================ validasiya ============================== //

    [Fact]
    public void Validator_rejects_non_image_content_for_fines()
    {
        var exe = new byte[] { 0x4D, 0x5A, 0x90, 0x00 }; // MZ — Windows icra faylı
        var ex = Assert.Throws<EvidenceValidationException>(
            () => EvidencePayloadValidator.Validate(exe, "zerersiz.jpg", ownerType: UploadOwnerType.Fine));
        Assert.Contains("şəkil deyil", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validator_blocks_pdf_for_fine_but_allows_it_for_employee_document()
    {
        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\nfake");

        Assert.Throws<EvidenceValidationException>(
            () => EvidencePayloadValidator.Validate(pdf, "sened.pdf", ownerType: UploadOwnerType.Fine));

        // İşçi sənədi üçün EYNİ fayl qanunidir (SEC-018 — sahib tipinə görə ayrılmış siyahı).
        EvidencePayloadValidator.Validate(pdf, "sened.pdf", ownerType: UploadOwnerType.EmployeeDocument);
    }

    [Fact]
    public void Validator_rejects_pdf_named_file_whose_content_is_not_pdf()
    {
        var notPdf = new byte[] { 0x50, 0x4B, 0x03, 0x04 };
        Assert.Throws<EvidenceValidationException>(
            () => EvidencePayloadValidator.Validate(notPdf, "sened.pdf", ownerType: UploadOwnerType.EmployeeDocument));
    }

    [Fact]
    public void Validator_unknown_owner_type_falls_back_to_narrowest_set()
    {
        // Fail-closed: siyahıda olmayan tip yalnız şəkil qəbul edir.
        var allowed = EvidencePayloadValidator.AllowedExtensionsFor((UploadOwnerType)999);
        Assert.DoesNotContain(".pdf", allowed);
        Assert.Contains(".jpg", allowed);
    }

    // ============================== növbə ================================= //

    [Fact]
    public async Task Queue_rejects_invalid_payload_before_writing_to_disk()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out var spoolDir);

        await Assert.ThrowsAsync<EvidenceValidationException>(() => queue.EnqueueAsync(
            tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "zerersiz.jpg", new byte[] { 0x4D, 0x5A }, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        // Yararsız fayl DİSKƏ ÜMUMİYYƏTLƏ DÜŞMÜR.
        Assert.Empty(Directory.GetFiles(spoolDir));
    }

    [Fact]
    public async Task Queue_refuses_rows_from_a_different_tenant()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);

        await Assert.ThrowsAsync<ArgumentException>(() => queue.EnqueueAsync(
            Guid.NewGuid(), UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Claim_makes_item_invisible_to_a_second_worker()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var now = DateTimeOffset.UtcNow;

        await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);

        var first = await queue.ClaimPendingAsync(now);
        var second = await queue.ClaimPendingAsync(now);

        Assert.Single(first);
        Assert.Equal(UploadStatus.Processing, first[0].Status);
        // İkinci işçi eyni sətri GÖRMÜR — ikiqat yükləmə struktur olaraq mümkün deyil.
        Assert.Empty(second);
    }

    [Fact]
    public async Task Claimed_item_returns_to_the_queue_after_the_stale_window()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _, new EvidenceQueueOptions { ClaimStaleAfterSeconds = 60 });
        var now = DateTimeOffset.UtcNow;

        await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);
        await queue.ClaimPendingAsync(now);

        // Proses `PROCESSING`-də çökdü — element ƏBƏDİ ilişməməlidir.
        var afterStale = await queue.ClaimPendingAsync(now.AddSeconds(61));
        Assert.Single(afterStale);
    }

    [Fact]
    public async Task MarkFailed_applies_the_backoff_schedule_and_returns_the_item_to_pending()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _, new EvidenceQueueOptions { BackoffSeconds = new[] { 30, 120, 600 } });
        var now = DateTimeOffset.UtcNow;

        var id = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);
        await queue.ClaimPendingAsync(now);

        var next = await queue.MarkFailedAsync(id, "şəbəkə yoxdur", now);
        Assert.Equal(now.AddSeconds(30), next);

        // Backoff bitmədən element seçilmir...
        Assert.Empty(await queue.ListPendingAsync(now.AddSeconds(10)));
        // ...bitəndən sonra isə seçilir (status `PENDING`-ə qaytarılıb).
        Assert.Single(await queue.ListPendingAsync(now.AddSeconds(31)));
    }

    [Fact]
    public async Task Rejected_item_leaves_the_queue_permanently_but_keeps_its_spool_file()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var now = DateTimeOffset.UtcNow;

        var id = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);
        await queue.MarkRejectedAsync(id, "5 MB-dan böyükdür", now);

        Assert.Empty(await queue.ClaimPendingAsync(now.AddHours(5)));

        // Spool faylı QALIR — hədd geri qaldırılsa admin onu yenidən növbəyə sala bilər.
        var item = await queue.GetAsync(id);
        Assert.NotNull(item);
        Assert.True(File.Exists(item!.SpoolPath));

        Assert.True(await queue.RequeueRejectedAsync(id, now));
        Assert.Single(await queue.ClaimPendingAsync(now));
    }

    [Fact]
    public async Task RequeueRejected_refuses_when_the_spool_file_is_gone()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var now = DateTimeOffset.UtcNow;

        var id = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);
        await queue.MarkRejectedAsync(id, "yararsız", now);
        File.Delete((await queue.GetAsync(id))!.SpoolPath);

        // `PENDING` etmək daha pis vəziyyət yaradardı — oxu xətası backoff ilə əbədi təkrarlanardı.
        Assert.False(await queue.RequeueRejectedAsync(id, now));
    }

    [Fact]
    public async Task Purge_never_deletes_rows_whose_link_is_still_pending()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var now = DateTimeOffset.UtcNow;

        var linked = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "a.jpg", Jpeg(), now, now);
        var orphan = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "b.jpg", Jpeg(), now, now);

        await queue.MarkUploadedAsync(linked, StorageReference.Drive("f1", Guid.NewGuid()), now);
        await queue.MarkUploadedAsync(orphan, StorageReference.Drive("f2", Guid.NewGuid()), now);
        await queue.MarkLinkPendingAsync(orphan, "baza əlçatmazdır", now);

        var deleted = await queue.PurgeUploadedAsync(now.AddDays(1));

        Assert.Equal(1, deleted);
        Assert.Null(await queue.GetAsync(linked));
        // Sübutsuz qalmış cərimənin borcu SİLİNMİR.
        Assert.NotNull(await queue.GetAsync(orphan));
    }

    // ============================== işçi ================================== //

    [Fact]
    public async Task Worker_uploads_and_writes_the_owner_link()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var api = new FakeDriveApi();
        var links = new RecordingLinkWriter();
        var worker = NewWorker(queue, api, tenantId, links, out _);
        var now = DateTimeOffset.UtcNow;
        var fineId = Guid.NewGuid().ToString();

        await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, fineId, Guid.NewGuid(), "foto.jpg", Jpeg(), now, now);
        var report = await worker.RunOnceAsync(now);

        Assert.Equal(1, report.Uploaded);
        Assert.Equal(1, report.LinksWritten);
        Assert.Equal(0, report.Failed);
        Assert.Single(links.Written);
        Assert.Equal(fineId, links.Written[0].OwnerId);
    }

    [Fact]
    public async Task Worker_does_not_swallow_an_upload_failure()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var api = new FakeDriveApi { FailUploads = true };
        var worker = NewWorker(queue, api, tenantId, new RecordingLinkWriter(), out _);
        var now = DateTimeOffset.UtcNow;

        var id = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);
        var report = await worker.RunOnceAsync(now);

        // «Uğurlu» kimi qeyd olunmur: sayğac, xəta mətni və sətir statusu — üçü də uyğun gəlir.
        Assert.Equal(0, report.Uploaded);
        Assert.Equal(1, report.Failed);
        Assert.NotEmpty(report.Errors);

        var item = await queue.GetAsync(id);
        Assert.Equal(UploadStatus.Pending, item!.Status);
        Assert.Equal(1, item.Attempts);
        Assert.False(string.IsNullOrEmpty(item.LastError));
    }

    [Fact]
    public async Task Worker_marks_link_pending_when_the_owner_row_update_fails_and_retries_it_later()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var api = new FakeDriveApi();
        var links = new RecordingLinkWriter { FailNext = true };
        var worker = NewWorker(queue, api, tenantId, links, out _);
        var now = DateTimeOffset.UtcNow;

        var id = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);

        var first = await worker.RunOnceAsync(now);
        Assert.Equal(1, first.Uploaded);
        Assert.Equal(1, first.LinksPending);

        var pending = await queue.GetAsync(id);
        Assert.True(pending!.LinkPending);
        Assert.Equal(UploadStatus.Uploaded, pending.Status);

        // İkinci dövrədə YALNIZ yazı təkrarlanır — Drive-a İKİNCİ nüsxə getmir.
        var uploadsAfterFirst = api.UploadCount;
        links.FailNext = false;
        var second = await worker.RunOnceAsync(now.AddMinutes(30));

        Assert.Equal(1, second.LinksWritten);
        Assert.Equal(uploadsAfterFirst, api.UploadCount);
        Assert.False((await queue.GetAsync(id))!.LinkPending);
    }

    [Fact]
    public async Task Worker_releases_the_claim_when_there_is_no_active_connection()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var factory = new FakeProviderFactory(null);
        var worker = new EvidenceUploadWorker(
            queue, factory, TenantScope.Create(tenantId), tenantId,
            NullLogger<EvidenceUploadWorker>.Instance, new RecordingLinkWriter());
        var now = DateTimeOffset.UtcNow;

        await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(), now, now);

        var report = await worker.RunOnceAsync(now);

        Assert.True(report.SkippedNoConnection);
        Assert.NotEmpty(report.Errors);
        // Claim DƏRHAL geri qaytarılır — şəkil köhnəlmə müddəti boyu «görünməz» qalmır.
        Assert.Single(await queue.ListPendingAsync(now));
    }

    [Fact]
    public async Task Worker_rejects_an_item_whose_payload_became_invalid_and_does_not_loop_forever()
    {
        var tenantId = Guid.NewGuid();
        // Növbə 5 MB-la qurulub; provider isə həddi 1 KB-a salınmış tenant-ı təmsil edir.
        using var queue = NewQueue(tenantId, out _);
        var api = new FakeDriveApi();
        var worker = NewWorker(queue, api, tenantId, new RecordingLinkWriter(), out _,
            new EvidenceImageOptions { MaxUploadBytes = 16 });
        var now = DateTimeOffset.UtcNow;

        var id = await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(),
            "foto.jpg", Jpeg(2048), now, now);

        var report = await worker.RunOnceAsync(now);

        Assert.Equal(1, report.Rejected);
        Assert.Equal(0, report.Failed);
        Assert.Equal(UploadStatus.Rejected, (await queue.GetAsync(id))!.Status);
        // Sonsuz dövrə YOXDUR: sətir bir daha seçilmir.
        Assert.Empty(await queue.ClaimPendingAsync(now.AddDays(1)));
    }

    [Fact]
    public async Task Worker_continues_with_the_next_item_after_one_fails()
    {
        var tenantId = Guid.NewGuid();
        using var queue = NewQueue(tenantId, out _);
        var api = new FakeDriveApi { FailUploadOfFileNamed = "pis.jpg" };
        var worker = NewWorker(queue, api, tenantId, new RecordingLinkWriter(), out _);
        var now = DateTimeOffset.UtcNow;

        await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(), "pis.jpg", Jpeg(), now, now);
        await queue.EnqueueAsync(tenantId, UploadOwnerType.Fine, Guid.NewGuid().ToString(), Guid.NewGuid(), "yaxsi.jpg", Jpeg(), now, now);

        var report = await worker.RunOnceAsync(now);

        // Bir şəklin nasazlığı növbəni DAYANDIRMIR.
        Assert.Equal(2, report.Attempted);
        Assert.Equal(1, report.Failed);
        Assert.Equal(1, report.Uploaded);
    }

    // ============================== kvota ================================= //

    [Fact]
    public async Task QuotaMonitor_warns_once_at_the_threshold_and_respects_the_cooldown()
    {
        var tenantId = Guid.NewGuid();
        var repo = new FakeConnectionRepository(tenantId, new QuotaStatus(91, 100));
        var notifier = new RecordingNotifier();
        var monitor = NewMonitor(repo, notifier, tenantId, new QuotaStatus(91, 100));
        var now = DateTimeOffset.UtcNow;

        var first = await monitor.CheckAsync(now);
        Assert.True(first.WarningSent);
        Assert.Single(notifier.Sent);

        // Eyni hədd üçün ikinci gün TƏKRAR bildiriş getmir (alarm yorğunluğu).
        var second = await monitor.CheckAsync(now.AddDays(1));
        Assert.False(second.WarningSent);
        Assert.Single(notifier.Sent);
    }

    [Fact]
    public async Task QuotaMonitor_marks_the_connection_exceeded_when_the_account_is_full()
    {
        var tenantId = Guid.NewGuid();
        var repo = new FakeConnectionRepository(tenantId, new QuotaStatus(0, 100));
        var notifier = new RecordingNotifier();
        var monitor = NewMonitor(repo, notifier, tenantId, new QuotaStatus(100, 100));

        var result = await monitor.CheckAsync(DateTimeOffset.UtcNow);

        Assert.True(result.MarkedExceeded);
        Assert.True(repo.MarkedExceeded);
        Assert.Contains(notifier.Sent, s => s.Title.Contains("dolub", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task QuotaMonitor_treats_revoked_consent_differently_from_a_network_error()
    {
        var tenantId = Guid.NewGuid();
        var repo = new FakeConnectionRepository(tenantId, null);
        var notifier = new RecordingNotifier();
        var monitor = NewMonitor(repo, notifier, tenantId, quota: null, throwOnQuota:
            new DriveConsentRevokedException("invalid_grant"));

        var first = await monitor.CheckAsync(DateTimeOffset.UtcNow);

        Assert.True(first.MarkedRevoked);
        Assert.Single(notifier.Sent);

        // İDEMPOTENT: ikinci gün vəziyyət dəyişmir, yəni ikinci bildiriş də getmir.
        var second = await monitor.CheckAsync(DateTimeOffset.UtcNow.AddDays(1));
        Assert.False(second.MarkedRevoked);
        Assert.Single(notifier.Sent);
    }

    [Fact]
    public async Task QuotaMonitor_records_a_network_failure_instead_of_reporting_success()
    {
        var tenantId = Guid.NewGuid();
        var repo = new FakeConnectionRepository(tenantId, null);
        var notifier = new RecordingNotifier();
        var monitor = NewMonitor(repo, notifier, tenantId, quota: null,
            throwOnQuota: new DriveApiException("şəbəkə yoxdur"));

        var result = await monitor.CheckAsync(DateTimeOffset.UtcNow);

        Assert.False(result.Checked);
        Assert.False(result.MarkedRevoked);
        Assert.NotNull(result.Error);
        // Səbəb `last_error` sütununa yazılır — sükutla itmir.
        Assert.NotNull(repo.RecordedError);
    }

    [Fact]
    public void QuotaStatus_handles_an_unlimited_plan_without_dividing_by_zero()
    {
        var unlimited = new QuotaStatus(123_456, null);
        Assert.False(unlimited.IsFull);
        Assert.Equal(0, unlimited.Percent);
    }

    // ============================ köməkçilər ============================== //

    private DriveFolderResolver NewResolver(FakeDriveApi api, out Guid connectionId)
    {
        connectionId = Guid.NewGuid();
        return new DriveFolderResolver(
            api, new InMemoryDriveFolderCache(), connectionId, NullLogger<DriveFolderResolver>.Instance);
    }

    private SqliteEvidenceUploadQueue NewQueue(
        Guid tenantId, out string spoolDir, EvidenceQueueOptions? options = null)
    {
        var root = Path.Combine(_workDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        spoolDir = Path.Combine(root, "spool");
        return new SqliteEvidenceUploadQueue(
            tenantId,
            NullLogger<SqliteEvidenceUploadQueue>.Instance,
            // Şifrələmə YOX: `SecretCipher` DPAPI master açarı yaradır və test mühitini maşın
            // vəziyyətinə bağlayardı. Şifrələmə yolunun özü `SecretCipher` testlərinin işidir;
            // burada növbənin DAVRANIŞI yoxlanılır.
            cipher: null,
            dbPath: Path.Combine(root, "evidence.db"),
            spoolDirectory: spoolDir,
            options: options);
    }

    private static EvidenceUploadWorker NewWorker(
        IEvidenceUploadQueue queue, FakeDriveApi api, Guid tenantId,
        RecordingLinkWriter links, out Guid connectionId, EvidenceImageOptions? imageOptions = null)
    {
        connectionId = Guid.NewGuid();
        var provider = new GoogleDriveStorageProvider(
            api,
            new DriveFolderResolver(api, new InMemoryDriveFolderCache(), connectionId, NullLogger<DriveFolderResolver>.Instance),
            new ImageFileCache(NullLogger<ImageFileCache>.Instance, Path.Combine(Path.GetTempPath(), "kompasos-drive-tests", Guid.NewGuid().ToString("N"))),
            connectionId,
            NullLogger<GoogleDriveStorageProvider>.Instance,
            options: imageOptions);

        return new EvidenceUploadWorker(
            queue, new FakeProviderFactory(provider), TenantScope.Create(tenantId), tenantId,
            NullLogger<EvidenceUploadWorker>.Instance, links);
    }

    private static DriveQuotaMonitor NewMonitor(
        FakeConnectionRepository repo, RecordingNotifier notifier, Guid tenantId,
        QuotaStatus? quota, Exception? throwOnQuota = null)
    {
        var provider = new StubQuotaProvider(quota ?? new QuotaStatus(0, 100), throwOnQuota);
        return new DriveQuotaMonitor(
            repo, new FakeProviderFactory(provider), notifier, TenantScope.Create(tenantId), tenantId,
            NullLogger<DriveQuotaMonitor>.Instance,
            new DriveQuotaOptions { WarningThreshold = 0.90, WarningCooldown = TimeSpan.FromDays(7) });
    }

    /// <summary>Minimal, lakin imzası HƏQİQİ JPEG olan bayt sırası — validator imza yoxlayır.</summary>
    private static byte[] Jpeg(int size = 64)
    {
        var data = new byte[Math.Max(4, size)];
        data[0] = 0xFF; data[1] = 0xD8; data[2] = 0xFF; data[3] = 0xE0;
        return data;
    }

    // ============================== saxtalar ============================== //

    /// <summary>Yaddaşda işləyən Drive — qovluq ağacını və yükləmələri saxlayır.</summary>
    private sealed class FakeDriveApi : IDriveApi
    {
        private readonly ConcurrentDictionary<string, (string Name, string? ParentId)> _folders = new();
        private readonly ConcurrentDictionary<string, string> _files = new();

        public int EnsureFolderCalls;
        public int UploadCount;
        public bool FailUploads;
        public string? FailUploadOfFileNamed;
        public string? FailFolderNamed;
        public QuotaStatus Quota { get; set; } = new(0, 100);

        public Task<string?> FindFolderAsync(string name, string? parentId, CancellationToken ct = default)
        {
            foreach (var (id, folder) in _folders)
                if (folder.Name == name && folder.ParentId == parentId) return Task.FromResult<string?>(id);
            return Task.FromResult<string?>(null);
        }

        public Task<string> CreateFolderAsync(string name, string? parentId, CancellationToken ct = default)
        {
            var id = "fld_" + Guid.NewGuid().ToString("N")[..8];
            _folders[id] = (name, parentId);
            return Task.FromResult(id);
        }

        public async Task<string> EnsureFolderAsync(string name, string? parentId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref EnsureFolderCalls);
            if (FailFolderNamed is not null && name == FailFolderNamed)
                throw new DriveApiException($"qovluq yaradıla bilmədi: {name}");
            return await FindFolderAsync(name, parentId, ct).ConfigureAwait(false)
                   ?? await CreateFolderAsync(name, parentId, ct).ConfigureAwait(false);
        }

        public Task<string> UploadFileAsync(string fileName, byte[] content, string parentId, string mimeType, CancellationToken ct = default)
        {
            if (FailUploads) throw new DriveApiException("şəbəkə yoxdur");
            if (FailUploadOfFileNamed is not null && fileName.Contains(FailUploadOfFileNamed, StringComparison.Ordinal))
                throw new DriveApiException("bu fayl yüklənmədi");
            Interlocked.Increment(ref UploadCount);
            var id = "fil_" + Guid.NewGuid().ToString("N")[..8];
            _files[id] = parentId;
            return Task.FromResult(id);
        }

        public async Task<DriveUploadResult> UploadFileResumableAsync(
            string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            return new DriveUploadResult(await UploadFileAsync(fileName, copy.ToArray(), parentId, mimeType, ct), null);
        }

        public Task<byte[]> DownloadFileAsync(string fileId, CancellationToken ct = default) =>
            Task.FromResult(Jpeg());

        public Task<bool> DeleteFileAsync(string fileId, CancellationToken ct = default) =>
            Task.FromResult(_files.TryRemove(fileId, out _));

        public Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default) => Task.FromResult(Quota);

        public Task<string> GetAccountEmailAsync(CancellationToken ct = default) =>
            Task.FromResult("test@example.com");

        public Task GrantReaderAsync(string fileId, string email, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string> GetWebViewLinkAsync(string fileId, CancellationToken ct = default) =>
            Task.FromResult($"https://drive.google.com/file/d/{fileId}/view");

        /// <summary>Qovluğun tam yolu — testin oxunaqlı iddiası üçün.</summary>
        public string PathOf(string folderId)
        {
            var parts = new List<string>();
            var current = folderId;
            while (_folders.TryGetValue(current, out var folder))
            {
                parts.Insert(0, folder.Name);
                if (folder.ParentId is null) break;
                current = folder.ParentId;
            }
            return string.Join("/", parts);
        }
    }

    private sealed class FakeProviderFactory : IDriveProviderFactory
    {
        private readonly IEvidenceStorageProvider? _provider;
        public FakeProviderFactory(IEvidenceStorageProvider? provider) => _provider = provider;

        public Task<IEvidenceStorageProvider> ForConnectionAsync(Guid connectionId, CancellationToken ct = default) =>
            _provider is null ? throw new NoActiveDriveConnectionException() : Task.FromResult(_provider);

        public Task<IEvidenceStorageProvider> GetActiveAsync(CancellationToken ct = default) =>
            _provider is null ? throw new NoActiveDriveConnectionException() : Task.FromResult(_provider);

        public void Invalidate(Guid connectionId) { }
    }

    private sealed class StubQuotaProvider : IEvidenceStorageProvider
    {
        private readonly QuotaStatus _quota;
        private readonly Exception? _throw;
        public StubQuotaProvider(QuotaStatus quota, Exception? toThrow) { _quota = quota; _throw = toThrow; }

        public Guid ConnectionId { get; } = Guid.NewGuid();

        public Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default) =>
            _throw is not null ? Task.FromException<QuotaStatus>(_throw) : Task.FromResult(_quota);

        public Task<StorageReference> UploadAsync(byte[] fileBytes, string fileName, Guid storeId, DateTimeOffset takenAtUtc, UploadOwnerType ownerType, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<byte[]> GetImageBytesAsync(StorageReference reference, ImageSize size, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteAsync(StorageReference reference, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingLinkWriter : IUploadOwnerLinkWriter
    {
        public bool FailNext { get; set; }
        public List<(UploadOwnerType OwnerType, string OwnerId, StorageReference Reference)> Written { get; } = new();

        public Task WriteAsync(
            TenantScope scope, Guid tenantId, UploadOwnerType ownerType, string ownerId,
            StorageReference reference, CancellationToken ct = default)
        {
            if (FailNext) throw new InvalidOperationException("baza əlçatmazdır");
            Written.Add((ownerType, ownerId, reference));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingNotifier : IDriveQuotaNotifier
    {
        public List<(string Category, string Title, string Body, bool Critical)> Sent { get; } = new();

        public Task NotifyAsync(Guid tenantId, string category, string titleAz, string bodyAz, bool isCritical, CancellationToken ct = default)
        {
            Sent.Add((category, titleAz, bodyAz, isCritical));
            return Task.CompletedTask;
        }
    }

    /// <summary>Yaddaşda `drive_connections` — vəziyyət keçidlərinin idempotentliyini yoxlamaq üçün.</summary>
    private sealed class FakeConnectionRepository : IDriveConnectionRepository
    {
        private DriveConnection _connection;

        public FakeConnectionRepository(Guid tenantId, QuotaStatus? quota)
        {
            _connection = new DriveConnection(
                Guid.NewGuid(), tenantId, "hesab@example.com", DriveConnectionStatus.Active,
                QuotaUsedBytes: quota?.UsedBytes, QuotaTotalBytes: quota?.TotalBytes);
        }

        public bool MarkedExceeded { get; private set; }
        public string? RecordedError { get; private set; }

        public Task<IReadOnlyList<DriveConnection>> ListAllAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DriveConnection>>(new[] { _connection });

        public Task<DriveConnection?> GetAsync(TenantScope scope, Guid tenantId, Guid connectionId, CancellationToken ct = default) =>
            Task.FromResult<DriveConnection?>(_connection);

        public Task<DriveConnection?> GetActiveAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<DriveConnection?>(
                _connection.Status == DriveConnectionStatus.Active ? _connection : null);

        public Task<DriveConnection> RequireActiveAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(_connection);

        public Task<DriveConnection> ConnectAsync(TenantScope scope, Guid tenantId, string googleAccountEmail, string refreshToken, Guid? connectedBy, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string> GetRefreshTokenAsync(TenantScope scope, Guid tenantId, Guid connectionId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateQuotaAsync(TenantScope scope, Guid tenantId, Guid connectionId, QuotaStatus quota, DateTimeOffset nowUtc, bool markExceeded, CancellationToken ct = default)
        {
            MarkedExceeded |= markExceeded;
            _connection = _connection with
            {
                QuotaUsedBytes = quota.UsedBytes,
                QuotaTotalBytes = quota.TotalBytes,
                Status = markExceeded ? DriveConnectionStatus.QuotaExceeded : _connection.Status,
            };
            return Task.CompletedTask;
        }

        public Task<bool> MarkRevokedAsync(TenantScope scope, Guid tenantId, Guid connectionId, DateTimeOffset nowUtc, CancellationToken ct = default)
        {
            if (_connection.Status is not (DriveConnectionStatus.Active or DriveConnectionStatus.QuotaExceeded))
                return Task.FromResult(false);
            _connection = _connection with { Status = DriveConnectionStatus.Revoked };
            return Task.FromResult(true);
        }

        public Task MarkQuotaWarningSentAsync(TenantScope scope, Guid tenantId, Guid connectionId, DateTimeOffset nowUtc, CancellationToken ct = default)
        {
            _connection = _connection with { QuotaWarningSentAtUtc = nowUtc };
            return Task.CompletedTask;
        }

        public Task SetRootFolderAsync(TenantScope scope, Guid tenantId, Guid connectionId, string folderId, CancellationToken ct = default)
        {
            _connection = _connection with { RootFolderId = folderId };
            return Task.CompletedTask;
        }

        public Task RecordErrorAsync(TenantScope scope, Guid tenantId, Guid connectionId, string message, CancellationToken ct = default)
        {
            RecordedError = message;
            return Task.CompletedTask;
        }
    }
}
