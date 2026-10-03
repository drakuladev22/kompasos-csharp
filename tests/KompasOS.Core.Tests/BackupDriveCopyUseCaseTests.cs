using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

public sealed class BackupDriveCopyUseCaseTests
{
    private static readonly Guid Tenant = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Turning_the_copy_on_is_audited_and_reaches_the_port()
    {
        var (uc, drive, audit) = Make(BackupDriveAvailability.Ready);

        await uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: true);

        Assert.True(drive.Enabled);
        Assert.Contains(audit.Entries, e => e.Action == "backup.drive_copy.enabled");
    }

    [Fact]
    public async Task Turning_the_copy_off_is_audited()
    {
        var (uc, drive, audit) = Make(BackupDriveAvailability.Ready);
        drive.Enabled = true;

        await uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: false);

        Assert.False(drive.Enabled);
        Assert.Contains(audit.Entries, e => e.Action == "backup.drive_copy.disabled");
    }

    /// <summary>Drive qoşulu deyilsə açar AÇILMIR və səbəb istifadəçi dilindədir; audit yazılmır.</summary>
    [Fact]
    public async Task It_cannot_be_turned_on_without_a_drive_connection()
    {
        var (uc, drive, audit) = Make(BackupDriveAvailability.NoConnection);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: true));

        Assert.Contains("Drive bağlantısı", ex.Message, StringComparison.Ordinal);
        Assert.False(drive.Enabled);
        Assert.DoesNotContain(audit.Entries, e => e.Action.StartsWith("backup.drive_copy", StringComparison.Ordinal));
    }

    /// <summary>Bağlamaq həmişə mümkündür — bağlantı itsə belə operator yükləməni dayandıra bilməlidir.</summary>
    [Fact]
    public async Task It_can_always_be_turned_off()
    {
        var (uc, drive, _) = Make(BackupDriveAvailability.NoConnection);
        drive.Enabled = true;

        await uc.SetDriveCopyAsync(Tenant, Ceo(), enabled: false);

        Assert.False(drive.Enabled);
    }

    [Fact]
    public async Task A_seller_cannot_touch_the_switch()
    {
        var (uc, _, _) = Make(BackupDriveAvailability.Ready);
        var seller = MakeEmployee(SystemRole.Seller);
        seller.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: seller.Id));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.SetDriveCopyAsync(Tenant, seller, enabled: true));
    }

    [Fact]
    public async Task Restore_points_carry_the_drive_state()
    {
        var (uc, drive, _) = Make(BackupDriveAvailability.Ready);
        var record = new BackupRecord(Guid.NewGuid(), Tenant, @"D:\a.kbak", 10, "sha256:x", BackupType.Nightly, T0, 30);
        drive.Catalog.Add(record);
        drive.States[record.Id] = new BackupDriveRecordState(record.Id, BackupDriveCopyState.Uploaded, T0, null);

        var points = await uc.RestorePointsAsync(Tenant, Ceo());

        Assert.Equal(BackupDriveCopyState.Uploaded, Assert.Single(points).Drive!.State);
    }

    [Fact]
    public async Task Without_a_drive_port_the_status_says_not_configured()
    {
        var uc = new BackupAccessUseCase(new StubCatalog(new()), new StubOps(), new StubSetup(), new FixedClock(T0), new RecordingAudit());

        var status = await uc.GetDriveStatusAsync(Tenant, Ceo());

        Assert.Equal(BackupDriveAvailability.NotConfigured, status.Availability);
    }

    [Fact]
    public async Task Upload_now_runs_one_tour()
    {
        var (uc, drive, _) = Make(BackupDriveAvailability.Ready);

        await uc.UploadToDriveNowAsync(Tenant, Ceo());

        Assert.Equal(1, drive.Tours);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static Employee Ceo()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: ceo.Id));
        return ceo;
    }

    private static (BackupAccessUseCase Uc, StubDrive Drive, RecordingAudit Audit) Make(BackupDriveAvailability availability)
    {
        var drive = new StubDrive(availability);
        var audit = new RecordingAudit();
        var uc = new BackupAccessUseCase(new StubCatalog(drive.Catalog), new StubOps(), new StubSetup(), new FixedClock(T0), audit, drive);
        return (uc, drive, audit);
    }

    private sealed class StubDrive : IBackupDriveCopy
    {
        private readonly BackupDriveAvailability _availability;
        public StubDrive(BackupDriveAvailability availability) => _availability = availability;

        public bool Enabled { get; set; }
        public int Tours { get; private set; }
        public List<BackupRecord> Catalog { get; } = new();
        public Dictionary<Guid, BackupDriveRecordState> States { get; } = new();

        public Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default) =>
            Task.FromResult(new BackupDriveStatus(_availability, Enabled, "sahib@example.com"));

        public Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
            TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupDriveRecordState>>(
                States.Where(kv => recordIds.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));

        public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default)
        {
            Enabled = enabled;
            return Task.CompletedTask;
        }

        public Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)
        {
            Tours++;
            return Task.FromResult(BackupDriveTourResult.Nothing);
        }
    }

    private sealed class StubCatalog : IBackupCatalog
    {
        private readonly List<BackupRecord> _records;
        public StubCatalog(List<BackupRecord> records) => _records = records;
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid t, int lim, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(_records.ToList());
    }

    private sealed class StubOps : IBackupOperations
    {
        public Task<BackupRecord> CreateAsync(TenantScope scope, BackupType type, CancellationToken ct = default) =>
            Task.FromResult(new BackupRecord(Guid.NewGuid(), scope.TenantId, @"D:\k.kbak", 1, "sha256:x", type, T0, 30));

        public Task<BackupVerification> VerifyAsync(TenantScope scope, BackupRecord record, string password, CancellationToken ct = default) =>
            Task.FromResult(new BackupVerification(1, 1, T0, Array.Empty<string>()));

        public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(IReadOnlyList<BackupRecord> records, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupFileState>>(records.ToDictionary(r => r.Id, _ => BackupFileState.Present));
    }

    private sealed class StubSetup : IBackupSetup
    {
        public Task<BackupSettings?> GetSettingsAsync(TenantScope scope, CancellationToken ct = default) =>
            Task.FromResult<BackupSettings?>(null);
        public Task<BackupSettings> ConfigureAsync(TenantScope scope, string folderPath, string password, Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));
        public Task<BackupSettings> ChangeFolderAsync(TenantScope scope, string folderPath, Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));
        public Task ChangePasswordAsync(TenantScope scope, string current, string next, Guid actorId, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new BackupFolderProbe(true, null));
    }
}
