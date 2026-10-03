using System.Net;
using System.Security.Cryptography;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public sealed class BackupDriveCopyServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
#pragma warning disable CS0618 // test scope-u
    private static readonly TenantScope Scope = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kompasos-drive-" + Guid.NewGuid().ToString("N"));

    public BackupDriveCopyServiceTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task The_newest_pending_backup_is_uploaded_and_recorded()
    {
        var (svc, store, api) = Make();
        var record = store.AddPending(WriteFile("a.kbak", 3000), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Uploaded);
        Assert.Equal("drive-1", store.Rows[record].FileId);
        Assert.Equal(FakeClients.ConnectionId, store.Rows[record].ConnectionId);
        Assert.Equal(BackupDrivePolicy.FolderName, api.EnsuredFolder);
    }

    [Fact]
    public async Task A_checksum_mismatch_deletes_the_drive_file_and_keeps_waiting()
    {
        var (svc, store, api) = Make();
        api.CorruptMd5 = true;
        var record = store.AddPending(WriteFile("a.kbak", 3000), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Failed);
        Assert.Null(store.Rows[record].FileId);
        Assert.Contains("MD5", store.Rows[record].LastError, StringComparison.Ordinal);
        Assert.Contains("drive-1", api.Deleted);
    }

    /// <summary>Review Focus #5.</summary>
    [Fact]
    public async Task A_file_this_computer_cannot_see_is_released_without_touching_drive()
    {
        var (svc, store, api) = Make();
        var record = store.AddPending(Path.Combine(_dir, "yoxdur.kbak"), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(0, api.Uploads);
        Assert.Equal(0, result.Failed);
        Assert.Null(store.Rows[record].ClaimedBy);
    }

    /// <summary>
    /// Final review #5 — kassa kompüteri server qovluğunu görmür; hər 15 dəqiqədən bir serverin
    /// yazdığı ƏSL səbəbi («kvota dolub») «fayl görünmür» ilə əvəz etməməlidir.
    /// </summary>
    [Fact]
    public async Task A_computer_that_cannot_see_the_file_keeps_the_real_reason()
    {
        var (svc, store, _) = Make();
        var record = store.AddPending(Path.Combine(_dir, "serverde.kbak"), Now.AddHours(-1));
        store.Rows[record].LastError = "Google Drive-da yer qalmayıb (kvota dolub).";

        await svc.UploadPendingAsync(Scope);

        Assert.Equal("Google Drive-da yer qalmayıb (kvota dolub).", store.Rows[record].LastError);
    }

    /// <summary>OAuth klienti bu kompüterdə yoxdur — nüsxəni başqa kompüter yükləyəcək; səbəb yazılmır.</summary>
    [Fact]
    public async Task A_computer_without_the_oauth_client_leaves_the_backup_to_others()
    {
        var (svc, store, api) = Make(out var clients);
        clients.OAuthHere = false;
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(0, result.Failed);
        Assert.Equal(0, api.Uploads);
        Assert.Null(store.Rows[record].LastError);
        Assert.Null(store.Rows[record].ClaimedBy);
    }

    /// <summary>
    /// Final review #1 — məs. bu kompüter Drive tokenini aça bilmir (quraşdırma paketi olmadan
    /// qurulub). Səbəb sətirdə görünməli, götürmə buraxılmalı, gecikmə yenə hesablanmalıdır.
    /// </summary>
    [Fact]
    public async Task An_unexpected_error_is_recorded_and_releases_the_claim()
    {
        var (svc, store, _) = Make(out var clients);
        clients.ThrowOnActive = new System.Security.Cryptography.CryptographicException("açar uyğun deyil");
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddDays(-2));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Failed);
        Assert.Contains("CryptographicException", store.Rows[record].LastError, StringComparison.Ordinal);
        Assert.Null(store.Rows[record].ClaimedBy);
        Assert.NotNull(result.Overdue);
    }

    [Fact]
    public async Task A_timeout_is_recorded_as_a_reason()
    {
        var (svc, store, api) = Make();
        api.Throw = new TaskCanceledException("taymaut");
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        await svc.UploadPendingAsync(Scope);

        Assert.Contains("vaxt", store.Rows[record].LastError, StringComparison.Ordinal);
        Assert.Null(store.Rows[record].ClaimedBy);
    }

    /// <summary>Final review #2 — bir qeydin gözlənilməz xətası bütün saxlamanı dayandırmır.</summary>
    [Fact]
    public async Task TryDeleteCopy_defers_only_this_record_on_an_unexpected_store_error()
    {
        var (svc, store, _) = Make();
        store.ThrowOnDriveRef = new InvalidOperationException("baza");

        Assert.False(await svc.TryDeleteCopyAsync(Scope, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task TryDeleteCopy_defers_only_this_record_when_the_token_cannot_be_opened()
    {
        var (svc, store, _) = Make(out var clients);
        clients.ThrowOnConnection = new System.Security.Cryptography.CryptographicException("açar uyğun deyil");
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.False(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    [Fact]
    public async Task Without_an_active_connection_the_reason_is_recorded()
    {
        var (svc, store, _) = Make(connected: false);
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        await svc.UploadPendingAsync(Scope);

        Assert.Contains("bağlantısı yoxdur", store.Rows[record].LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoked_consent_is_explained()
    {
        var (svc, store, api) = Make();
        api.Throw = new DriveConsentRevokedException("invalid_grant", new Dictionary<string, string>());
        var record = store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        await svc.UploadPendingAsync(Scope);

        Assert.Contains("razılığı geri alınıb", store.Rows[record].LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_tour_uploads_at_most_three_backups_newest_first()
    {
        var (svc, store, _) = Make();
        var ids = Enumerable.Range(0, 5)
            .Select(i => store.AddPending(WriteFile($"{i}.kbak", 10), Now.AddHours(-i)))
            .ToList();

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(BackupDrivePolicy.MaxUploadsPerTour, result.Uploaded);
        Assert.All(ids.Take(3), id => Assert.NotNull(store.Rows[id].FileId));
        Assert.All(ids.Skip(3), id => Assert.Null(store.Rows[id].FileId));
    }

    [Fact]
    public async Task A_failed_backup_is_not_retried_in_the_same_tour()
    {
        var (svc, store, api) = Make();
        api.Throw = new DriveApiException("HTTP 500");
        store.AddPending(WriteFile("a.kbak", 10), Now.AddHours(-1));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.Equal(1, result.Failed);
        Assert.Equal(1, store.Claims);
    }

    [Fact]
    public async Task Overdue_is_reported_when_drive_has_nothing_fresh()
    {
        var (svc, store, api) = Make();
        api.Throw = new DriveQuotaExceededException("kvota", new Dictionary<string, string>());
        store.AddPending(WriteFile("a.kbak", 10), Now.AddDays(-2));

        var result = await svc.UploadPendingAsync(Scope);

        Assert.NotNull(result.Overdue);
        Assert.Contains("kvota", result.Overdue!.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TryDeleteCopy_without_a_drive_file_lets_pruning_continue()
    {
        var (svc, _, _) = Make();
        Assert.True(await svc.TryDeleteCopyAsync(Scope, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task TryDeleteCopy_removes_the_drive_file_through_the_recorded_connection()
    {
        var (svc, store, api) = Make();
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.True(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
        Assert.Contains("drive-9", api.Deleted);
    }

    /// <summary>Review Focus #3 — müvəqqəti xəta: nüsxə bu turda QALIR.</summary>
    [Fact]
    public async Task TryDeleteCopy_keeps_the_backup_on_a_temporary_drive_error()
    {
        var (svc, store, api) = Make();
        api.ThrowOnDelete = new DriveApiException("HTTP 503") { StatusCode = 503 };
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.False(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    /// <summary>Review Focus #3 — razılıq geri alınıb: fayl silinə bilməz, lokal silmə dayanmır.</summary>
    [Fact]
    public async Task TryDeleteCopy_lets_pruning_continue_when_consent_is_gone()
    {
        var (svc, store, api) = Make();
        api.ThrowOnDelete = new DriveConsentRevokedException("invalid_grant", new Dictionary<string, string>());
        var record = store.AddUploaded("drive-9", FakeClients.ConnectionId);

        Assert.True(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    [Fact]
    public async Task TryDeleteCopy_lets_pruning_continue_when_the_connection_is_gone()
    {
        var (svc, store, _) = Make();
        var record = store.AddUploaded("drive-9", Guid.NewGuid());   // fabrik bu bağlantını tanımır

        Assert.True(await svc.TryDeleteCopyAsync(Scope, record, CancellationToken.None));
    }

    [Fact]
    public async Task Status_without_migration_says_so()
    {
        var (svc, store, _) = Make();
        store.MigrationMissing = true;

        Assert.Equal(BackupDriveAvailability.MigrationMissing, (await svc.GetStatusAsync(Scope)).Availability);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private (BackupDriveCopyService Svc, FakeStore Store, FakeApi Api) Make(bool connected = true) => Make(out _, connected);

    private (BackupDriveCopyService Svc, FakeStore Store, FakeApi Api) Make(out FakeClients clients, bool connected = true)
    {
        var store = new FakeStore();
        var api = new FakeApi();
        clients = new FakeClients(api, connected);
        var svc = new BackupDriveCopyService(store, clients, new Clock(), NullLogger<BackupDriveCopyService>.Instance);
        return (svc, store, api);
    }

    private string WriteFile(string name, int size)
    {
        var path = Path.Combine(_dir, name);
        var bytes = new byte[size];
        new Random(size).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    private sealed class Row
    {
        public required string StorageRef { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public string? FileId { get; set; }
        public Guid? ConnectionId { get; set; }
        public string? LastError { get; set; }
        public string? ClaimedBy { get; set; }
    }

    private sealed class FakeStore : IBackupDriveCopyStore
    {
        public Dictionary<Guid, Row> Rows { get; } = new();
        public int Claims { get; private set; }
        public bool MigrationMissing { get; set; }

        public Guid AddPending(string path, DateTimeOffset createdAt)
        {
            var id = Guid.NewGuid();
            Rows[id] = new Row { StorageRef = path, CreatedAt = createdAt };
            return id;
        }

        public Guid AddUploaded(string fileId, Guid connectionId)
        {
            var id = Guid.NewGuid();
            Rows[id] = new Row { StorageRef = "x.kbak", CreatedAt = Now, FileId = fileId, ConnectionId = connectionId };
            return id;
        }

        public Task<BackupDriveSettingsRow?> ReadSettingsAsync(TenantScope scope, CancellationToken ct) =>
            Task.FromResult(MigrationMissing ? null : new BackupDriveSettingsRow(true, true, Now.AddDays(-30)));

        public Task SetEnabledAsync(TenantScope scope, bool enabled, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<BackupDriveRecordRow>> ReadRecordsAsync(TenantScope scope, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<BackupDriveRecordRow>>(ids.Where(Rows.ContainsKey)
                .Select(id => new BackupDriveRecordRow(id, Rows[id].CreatedAt, Rows[id].FileId, null, Rows[id].LastError, true, Now.AddDays(-30)))
                .ToList());

        public Task<BackupDriveClaim?> TryClaimNextAsync(TenantScope scope, string machine, IReadOnlyCollection<Guid> skip, CancellationToken ct)
        {
            var next = Rows.Where(kv => kv.Value.FileId is null && kv.Value.ClaimedBy is null && !skip.Contains(kv.Key))
                .OrderByDescending(kv => kv.Value.CreatedAt).FirstOrDefault();
            if (next.Value is null) return Task.FromResult<BackupDriveClaim?>(null);
            Claims++;
            next.Value.ClaimedBy = machine;
            return Task.FromResult<BackupDriveClaim?>(new BackupDriveClaim(next.Key, next.Value.StorageRef));
        }

        public Task MarkUploadedAsync(TenantScope scope, Guid recordId, string fileId, Guid connectionId, CancellationToken ct)
        {
            Rows[recordId].FileId = fileId;
            Rows[recordId].ConnectionId = connectionId;
            Rows[recordId].ClaimedBy = null;
            return Task.CompletedTask;
        }

        public Exception? ThrowOnDriveRef { get; set; }

        public Task ReleaseAsync(TenantScope scope, Guid recordId, CancellationToken ct)
        {
            Rows[recordId].ClaimedBy = null;
            return Task.CompletedTask;
        }

        public Task ReleaseWithErrorAsync(TenantScope scope, Guid recordId, string error, CancellationToken ct)
        {
            Rows[recordId].LastError = error;
            Rows[recordId].ClaimedBy = null;
            return Task.CompletedTask;
        }

        public Task<BackupDriveSummary?> ReadSummaryAsync(TenantScope scope, CancellationToken ct)
        {
            var pending = Rows.Values.Where(r => r.FileId is null).OrderBy(r => r.CreatedAt).ToList();
            var uploaded = Rows.Values.Where(r => r.FileId is not null).Select(r => (DateTimeOffset?)r.CreatedAt).Max();
            return Task.FromResult<BackupDriveSummary?>(new BackupDriveSummary(
                uploaded, pending.FirstOrDefault()?.CreatedAt, pending.LastOrDefault(r => r.LastError is not null)?.LastError));
        }

        public Task<BackupDriveRef?> ReadDriveRefAsync(TenantScope scope, Guid recordId, CancellationToken ct) =>
            ThrowOnDriveRef is not null ? throw ThrowOnDriveRef : Task.FromResult(Rows.TryGetValue(recordId, out var r) && r.FileId is not null
                ? new BackupDriveRef(r.FileId, r.ConnectionId)
                : null);
    }

    private sealed class FakeClients : IBackupDriveClientFactory
    {
        public static readonly Guid ConnectionId = new("33333333-3333-3333-3333-333333333333");
        private readonly FakeApi _api;
        private readonly bool _connected;

        public FakeClients(FakeApi api, bool connected) { _api = api; _connected = connected; }

        public bool OAuthHere { get; set; } = true;
        public Exception? ThrowOnActive { get; set; }
        public Exception? ThrowOnConnection { get; set; }

        public Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct) =>
            Task.FromResult(!OAuthHere ? (BackupDriveAvailability.NotConfigured, (string?)null)
                : _connected ? (BackupDriveAvailability.Ready, (string?)"sahib@example.com")
                : (BackupDriveAvailability.NoConnection, null));

        public Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct)
        {
            if (ThrowOnActive is not null) throw ThrowOnActive;
            return Task.FromResult(_connected && OAuthHere ? new BackupDriveClientLease(_api, ConnectionId, "root") : null);
        }

        public Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct)
        {
            if (ThrowOnConnection is not null) throw ThrowOnConnection;
            return Task.FromResult(connectionId == ConnectionId ? new BackupDriveClientLease(_api, ConnectionId, "root") : null);
        }
    }

    private sealed class FakeApi : IDriveApi
    {
        public int Uploads { get; private set; }
        public string? EnsuredFolder { get; private set; }
        public bool CorruptMd5 { get; set; }
        public Exception? Throw { get; set; }
        public Exception? ThrowOnDelete { get; set; }
        public List<string> Deleted { get; } = new();

        public Task<string> EnsureFolderAsync(string name, string? parentId, CancellationToken ct = default)
        {
            EnsuredFolder = name;
            return Task.FromResult("folder-1");
        }

        public async Task<DriveUploadResult> UploadFileResumableAsync(
            string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default)
        {
            if (Throw is not null) throw Throw;
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            Uploads++;
            var md5 = CorruptMd5 ? "00" : Convert.ToHexString(MD5.HashData(copy.ToArray())).ToLowerInvariant();
            return new DriveUploadResult($"drive-{Uploads}", md5);
        }

        public Task<bool> DeleteFileAsync(string fileId, CancellationToken ct = default)
        {
            if (ThrowOnDelete is not null) throw ThrowOnDelete;
            Deleted.Add(fileId);
            return Task.FromResult(true);
        }

        public Task<string?> FindFolderAsync(string name, string? parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> CreateFolderAsync(string name, string? parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> UploadFileAsync(string fileName, byte[] content, string parentId, string mimeType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<byte[]> DownloadFileAsync(string fileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetAccountEmailAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task GrantReaderAsync(string fileId, string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetWebViewLinkAsync(string fileId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
