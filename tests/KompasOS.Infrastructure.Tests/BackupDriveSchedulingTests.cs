using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public sealed class BackupDriveSchedulingTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
#pragma warning disable CS0618 // test scope-u
    private static readonly TenantScope Scope = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618

    /// <summary>Review Focus #3 — Drive faylı silinə bilmədisə lokal nüsxə də bu turda QALIR.</summary>
    [Fact]
    public async Task Records_whose_drive_copy_could_not_be_removed_are_kept()
    {
        var a = Record(); var b = Record(); var c = Record();

        var deletable = await TenantBackupService.ReleaseDriveCopiesAsync(
            new[] { a, b, c }, r => Task.FromResult(r.Id != b.Id));

        Assert.Equal(new[] { a.Id, c.Id }, deletable.Select(r => r.Id));
    }

    [Fact]
    public async Task An_overdue_drive_copy_notifies_backup_managers_once_a_day()
    {
        if (!OperatingSystem.IsWindows()) return;
        var notifications = new FakeNotifications();
        var worker = Worker(notifications, new FakeDrive(new BackupDriveTourResult(0, 1, new BackupDriveOverdue(Now.AddDays(-2), "kvota dolub"))));

        await worker.CopyToDriveAsync(Scope, CancellationToken.None);

        var sent = Assert.Single(notifications.Sent);
        Assert.Equal(Permission.CanManageBackups, sent.Permission);
        Assert.Equal(BackupSchedulerWorker.CategoryBackup, sent.Content.Category);
        Assert.Equal("Ehtiyat nüsxə Drive-a yüklənmir", sent.Content.TitleAz);
        Assert.Contains("kvota dolub", sent.Content.BodyAz, StringComparison.Ordinal);
        Assert.NotNull(sent.OnceSince);
    }

    [Fact]
    public async Task A_healthy_tour_sends_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var notifications = new FakeNotifications();
        var worker = Worker(notifications, new FakeDrive(new BackupDriveTourResult(1, 0, null)));

        await worker.CopyToDriveAsync(Scope, CancellationToken.None);

        Assert.Empty(notifications.Sent);
    }

    [Fact]
    public async Task A_broken_tour_does_not_stop_the_worker()
    {
        if (!OperatingSystem.IsWindows()) return;
        var worker = Worker(new FakeNotifications(), new FakeDrive(null));

        Assert.Null(await worker.CopyToDriveAsync(Scope, CancellationToken.None));
    }

    /// <summary>
    /// Final review #4 — saxlama (Drive şəbəkə çağırışları ilə) nüsxənin DB sessiyası bağlanandan
    /// SONRA işləməlidir: `CreateCoreAsync` içində qalsaydı, sessiya açıq ikən pooler-in 15
    /// bağlantısından biri Drive cavabını dəqiqələrlə gözləyərdi (CLAUDE.md §7).
    /// </summary>
    [Fact]
    public void Pruning_runs_after_the_backup_session_is_closed()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "KompasOS.Infrastructure", "Backup", "TenantBackupService.cs"));
        var start = source.IndexOf("private async Task<BackupRecord?> CreateCoreAsync(", StringComparison.Ordinal);
        var end = start < 0 ? -1 : source.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "CreateCoreAsync tapılmadı.");
        Assert.DoesNotContain("PruneExpiredAsync(", source[start..end], StringComparison.Ordinal);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }

    private static BackupRecord Record() =>
        new(Guid.NewGuid(), Scope.TenantId, @"D:\x.kbak", 1, "sha256:x", BackupType.Nightly, Now, 30);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static BackupSchedulerWorker Worker(FakeNotifications notifications, FakeDrive drive)
    {
        var config = new NullConfig();
        var clock = new Clock();
        var backups = new TenantBackupService(config, clock, NullLogger<TenantBackupService>.Instance);
        return new BackupSchedulerWorker(backups, notifications, config, clock, NullLogger<BackupSchedulerWorker>.Instance, limits: null, driveCopy: drive);
    }

    private sealed class FakeDrive : IBackupDriveCopy
    {
        private readonly BackupDriveTourResult? _result;
        public FakeDrive(BackupDriveTourResult? result) => _result = result;

        public Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default) =>
            _result is null ? throw new InvalidOperationException("tur sındı") : Task.FromResult(_result);

        public Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed record Sent(Permission Permission, NotificationContent Content, DateTimeOffset? OnceSince);

    private sealed class FakeNotifications : INotificationWriter
    {
        public List<Sent> Sent { get; } = new();

        public Task<int> WriteToPermissionHoldersAsync(TenantScope tenantScope, Permission permission, Guid? subjectEmployeeId, Guid? storeId,
            NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null)
        {
            Sent.Add(new Sent(permission, content, onceSince));
            return Task.FromResult(1);
        }

        public Task<int> WriteAsync(TenantScope tenantScope, Guid recipientId, NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null) =>
            throw new NotSupportedException();

        public Task<int> WriteToActiveEmployeesAsync(TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds, Guid? exceptEmployeeId,
            NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null) =>
            throw new NotSupportedException();
    }

    private sealed class NullConfig : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<KompasConfig?>(null);
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }
}
