using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

public sealed class BackupDriveCopyViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_ready_drive_offers_the_switch_with_the_account()
    {
        var f = new Fixture(BackupDriveAvailability.Ready);
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.True(vm.CanChangeDrive);
        Assert.False(vm.IsDriveEnabled);
        Assert.Contains("sahib@example.com", vm.DriveStatusText, StringComparison.Ordinal);
        Assert.Null(vm.DriveReasonText);
    }

    /// <summary>Review Focus #1.</summary>
    [Fact]
    public async Task Migration_missing_disables_the_switch_with_the_reason()
    {
        var f = new Fixture(BackupDriveAvailability.MigrationMissing);
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.False(vm.CanChangeDrive);
        Assert.Contains("028", vm.DriveReasonText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turning_it_on_saves_and_starts_an_upload()
    {
        var f = new Fixture(BackupDriveAvailability.Ready);
        var vm = f.Vm();
        await vm.LoadAsync();

        vm.IsDriveEnabled = true;
        await vm.PendingDriveChange!;
        await vm.PendingDriveUpload!;

        Assert.True(f.Drive.Enabled);
        Assert.Equal(1, f.Drive.Tours);
        Assert.True(vm.IsDriveEnabled);
    }

    /// <summary>Saxlanmayan açar «açıq» görünməməlidir — ekran yenidən yüklənib həqiqəti göstərir.</summary>
    [Fact]
    public async Task A_refused_change_snaps_the_switch_back()
    {
        var f = new Fixture(BackupDriveAvailability.Ready) { RefuseSave = true };
        var vm = f.Vm();
        await vm.LoadAsync();

        vm.IsDriveEnabled = true;
        await vm.PendingDriveChange!;

        Assert.False(vm.IsDriveEnabled);
    }

    [Fact]
    public async Task Rows_show_the_drive_state_and_reason()
    {
        var f = new Fixture(BackupDriveAvailability.Ready);
        var uploaded = f.Add(T0);
        var failed = f.Add(T0.AddHours(-1));
        f.Drive.States[uploaded.Id] = new BackupDriveRecordState(uploaded.Id, BackupDriveCopyState.Uploaded, T0, null);
        f.Drive.States[failed.Id] = new BackupDriveRecordState(failed.Id, BackupDriveCopyState.Pending, null, "kvota dolub");
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.Equal("Drive-da var", vm.Points.Single(p => p.Point.Record.Id == uploaded.Id).DriveText);
        Assert.Contains("kvota dolub", vm.Points.Single(p => p.Point.Record.Id == failed.Id).DriveText, StringComparison.Ordinal);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private sealed class Fixture
    {
        private readonly BackupDriveAvailability _availability;
        public Fixture(BackupDriveAvailability availability)
        {
            _availability = availability;
            Drive = new StubDrive(this);
        }

        public Guid Tenant { get; } = Guid.NewGuid();
        public bool RefuseSave { get; init; }
        public List<BackupRecord> Records { get; } = new();
        public StubDrive Drive { get; }
        public BackupDriveAvailability Availability => _availability;

        public BackupRecord Add(DateTimeOffset at)
        {
            var r = new BackupRecord(Guid.NewGuid(), Tenant, @"D:\n\a.kbak", 10, "sha256:x", BackupType.Nightly, at, 30);
            Records.Add(r);
            return r;
        }

        public BackupAccessViewModel Vm()
        {
            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var scope = TenantScope.ForTests(Tenant);
            actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Ceo, scope, StoreScope.AllStores(scope));
#pragma warning restore CS0618
            actor.SetOverrides(new HashSet<Permission> { Permission.CanManageBackups }, new HashSet<Permission>());
            var uc = new BackupAccessUseCase(new Catalog(this), new Ops(), new Setup(), new Clock(), new NullAudit(), Drive);
            return new BackupAccessViewModel(uc, actor, NullLogger<BackupAccessViewModel>.Instance)
            {
                Report = (_, _, _) => { },
                Confirm = (_, _) => true,
            };
        }
    }

    private sealed class StubDrive : IBackupDriveCopy
    {
        private readonly Fixture _f;
        public StubDrive(Fixture f) => _f = f;
        public bool Enabled { get; private set; }
        public int Tours { get; private set; }
        public Dictionary<Guid, BackupDriveRecordState> States { get; } = new();

        public Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default) =>
            Task.FromResult(new BackupDriveStatus(_f.Availability, Enabled, "sahib@example.com"));

        public Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
            TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupDriveRecordState>>(new Dictionary<Guid, BackupDriveRecordState>(States));

        public Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default)
        {
            if (_f.RefuseSave) throw new BackupException("baza yazmadı");
            Enabled = enabled;
            return Task.CompletedTask;
        }

        public Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default)
        {
            Tours++;
            return Task.FromResult(new BackupDriveTourResult(1, 0, null));
        }
    }

    private sealed class Catalog : IBackupCatalog
    {
        private readonly Fixture _f;
        public Catalog(Fixture f) => _f = f;
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(_f.Records.ToList());
    }

    private sealed class Ops : IBackupOperations
    {
        public Task<BackupRecord> CreateAsync(TenantScope scope, BackupType type, CancellationToken ct = default) =>
            throw new NotSupportedException("Bu testdə nüsxə alınmır.");
        public Task<BackupVerification> VerifyAsync(TenantScope scope, BackupRecord record, string password, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(IReadOnlyList<BackupRecord> records, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupFileState>>(records.ToDictionary(r => r.Id, _ => BackupFileState.Present));
    }

    private sealed class Setup : IBackupSetup
    {
        public Task<BackupSettings?> GetSettingsAsync(TenantScope scope, CancellationToken ct = default) =>
            Task.FromResult<BackupSettings?>(new BackupSettings(scope.TenantId, @"D:\n", "sha256:fp", T0, T0, null, null));
        public Task<BackupSettings> ConfigureAsync(TenantScope scope, string folderPath, string password, Guid actorId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<BackupSettings> ChangeFolderAsync(TenantScope scope, string folderPath, Guid actorId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task ChangePasswordAsync(TenantScope scope, string current, string next, Guid actorId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new BackupFolderProbe(true, null));
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
