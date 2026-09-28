using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 7 — «Ehtiyat Nüsxə» ekranının qapısı: iki qatlı icazə, audit, bərpa şifrəsi
/// qaydası və saxta bərpa yolunun olmaması (canlı QA, 2026-09-27).
/// </summary>
public class BackupAccessUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Seller_Denied_Even_With_Flag()
    {
        // İkinci qat: rol Root/CEO olmalıdır — flag yetmir.
        var seller = MakeEmployee(SystemRole.Seller);
        seller.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: seller.Id));
        var (uc, _, _, _) = Make();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.RestorePointsAsync(Tenant, seller));
    }

    [Fact]
    public async Task Ceo_With_Explicit_Deny_Blocked_By_First_Layer()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Deny, GrantedBy: ceo.Id));
        var (uc, _, _, _) = Make();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.RestorePointsAsync(Tenant, ceo));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.CreateNowAsync(Tenant, ceo));
    }

    [Fact]
    public async Task Ceo_With_Flag_Can_List()
    {
        var (uc, _, _, _) = Make();
        Assert.Empty(await uc.RestorePointsAsync(Tenant, Ceo()));
    }

    [Fact]
    public async Task Create_Now_Yields_Manual_Backup_And_Is_Audited()
    {
        var (uc, ops, _, audit) = Make();

        await uc.CreateNowAsync(Tenant, Ceo());

        Assert.Equal(BackupType.Manual, ops.LastRequestedType);
        Assert.Contains(audit.Entries, e => e.Action == "backup.created_manually");
    }

    /// <summary>Qısa şifrə açarı qorumur — domen qaydası use case-də, ekrandan asılı olmadan.</summary>
    [Fact]
    public async Task A_Short_Recovery_Password_Is_Refused_Before_Any_Key_Is_Made()
    {
        var (uc, _, setup, _) = Make();

        await Assert.ThrowsAsync<ArgumentException>(() => uc.ConfigureAsync(Tenant, Ceo(), @"D:\Nusxeler", "qisa"));

        Assert.Equal(0, setup.ConfigureCalls);
    }

    [Fact]
    public async Task Configuring_Stores_The_Folder_And_Is_Audited()
    {
        var (uc, _, setup, audit) = Make();

        await uc.ConfigureAsync(Tenant, Ceo(), @"  \\server\nusxeler  ", "uzun-berpa-sifresi-2026");

        Assert.Equal(@"\\server\nusxeler", setup.LastFolder);
        Assert.Contains(audit.Entries, e => e.Action == "backup.configured");
    }

    /// <summary>Şifrəni təxmin etmə cəhdi izsiz qalmır.</summary>
    [Fact]
    public async Task A_Wrong_Password_On_Verify_Is_Audited_And_Rethrown()
    {
        var (uc, ops, _, audit) = Make();
        ops.WrongPassword = true;
        var record = new BackupRecord(Guid.NewGuid(), Tenant, @"D:\x.kbak", 10, "sha256:ab", BackupType.Nightly, T0, 30);

        await Assert.ThrowsAsync<BackupWrongPasswordException>(() => uc.VerifyAsync(Tenant, Ceo(), record, "sehv-sifre-12345"));

        Assert.Contains(audit.Entries, e => e.Action == "backup.verify.wrong_password");
    }

    [Fact]
    public async Task Status_Of_An_Unconfigured_Company_Says_So()
    {
        var (uc, _, _, _) = Make();

        var status = await uc.GetStatusAsync(Tenant, Ceo());

        Assert.False(status.IsConfigured);
        Assert.True(status.IsStale);
    }

    /// <summary>
    /// Saxta bərpa yolu QAYITMASIN: köhnə «bərpa» yalnız <c>restored_at</c>-ı möhürləyirdi və
    /// ekran uğur yazırdı. Bərpa gələndə yeni bazaya yükləmə kimi, ayrıca gələcək.
    /// </summary>
    [Fact]
    public void There_Is_No_Restore_Path_That_Only_Stamps_A_Date()
    {
        Assert.Null(typeof(BackupAccessUseCase).GetMethod("RestoreAsync"));
        Assert.Null(typeof(IBackupOperations).GetMethod("RestoreAsync"));
    }

    /// <summary>
    /// Canlı yoxlama (2026-09-28): Bakıda 03:00-da alınan gecə nüsxəsi UTC ilə əvvəlki günə düşür —
    /// etiket UTC-yə görə hesablananda hər səhər «Dünən» görünürdü.
    /// </summary>
    [Fact]
    public async Task Labels_follow_the_local_day_and_show_the_local_time()
    {
        var catalog = new StubCatalog();
        var nightly = new BackupRecord(Guid.NewGuid(), Tenant, @"D:
.kbak", 10, "sha256:ab",
            BackupType.Nightly, new DateTimeOffset(2026, 9, 27, 23, 0, 0, TimeSpan.Zero), 30);
        catalog.Records.Add(nightly);
        var now = new DateTimeOffset(2026, 9, 28, 6, 0, 0, TimeSpan.Zero);   // Bakı: 10:00
        var uc = new BackupAccessUseCase(catalog, new StubOps(), new StubSetup(), new FixedClock(now), new RecordingAudit());

        var baku = await uc.RestorePointsAsync(Tenant, Ceo(), localOffset: TimeSpan.FromHours(4));
        var utc = await uc.RestorePointsAsync(Tenant, Ceo());

        Assert.Equal("Bu gün · 03:00", baku.Single().LabelAz);
        Assert.Equal("Dünən · 23:00", utc.Single().LabelAz);
    }

    private static Employee Ceo()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: ceo.Id));
        return ceo;
    }

    private static (BackupAccessUseCase Uc, StubOps Ops, StubSetup Setup, RecordingAudit Audit) Make()
    {
        var ops = new StubOps();
        var setup = new StubSetup();
        var audit = new RecordingAudit();
        return (new BackupAccessUseCase(new StubCatalog(), ops, setup, new FixedClock(T0), audit), ops, setup, audit);
    }

    private sealed class StubCatalog : IBackupCatalog
    {
        public List<BackupRecord> Records { get; } = new();
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid t, int lim, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(Records.ToList());
    }

    private sealed class StubOps : IBackupOperations
    {
        public BackupType? LastRequestedType { get; private set; }
        public bool WrongPassword { get; set; }

        public Task<BackupRecord> CreateAsync(TenantScope scope, BackupType type, CancellationToken ct = default)
        {
            LastRequestedType = type;
            return Task.FromResult(new BackupRecord(Guid.NewGuid(), scope.TenantId, @"D:\k.kbak", 1, "sha256:x", type, T0, 30));
        }

        public Task<BackupVerification> VerifyAsync(TenantScope scope, BackupRecord record, string password, CancellationToken ct = default) =>
            WrongPassword
                ? throw new BackupWrongPasswordException()
                : Task.FromResult(new BackupVerification(1, 1, T0, Array.Empty<string>()));

        public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(IReadOnlyList<BackupRecord> records, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupFileState>>(records.ToDictionary(r => r.Id, _ => BackupFileState.Present));
    }

    private sealed class StubSetup : IBackupSetup
    {
        public int ConfigureCalls { get; private set; }
        public string? LastFolder { get; private set; }

        public Task<BackupSettings?> GetSettingsAsync(TenantScope scope, CancellationToken ct = default) =>
            Task.FromResult<BackupSettings?>(null);

        public Task<BackupSettings> ConfigureAsync(TenantScope scope, string folderPath, string password, Guid actorId, CancellationToken ct = default)
        {
            ConfigureCalls++;
            LastFolder = folderPath;
            return Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));
        }

        public Task<BackupSettings> ChangeFolderAsync(TenantScope scope, string folderPath, Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));

        public Task ChangePasswordAsync(TenantScope scope, string current, string next, Guid actorId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new BackupFolderProbe(true, null));
    }
}
