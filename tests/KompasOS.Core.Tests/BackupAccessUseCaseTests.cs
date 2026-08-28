using System;
using System.Collections.Generic;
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

/// <summary>SPEC bölmə 7 — BackupAccessUseCase iki-qatlı icazə qapısı invariantları.</summary>
public class BackupAccessUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Seller_Denied_Even_With_Flag()
    {
        // İkinci qat: rol Root/CEO olmalıdır — flag yetmir.
        var seller = MakeEmployee(SystemRole.Seller);
        seller.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: seller.Id));
        var uc = MakeUc();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.RestorePointsAsync(Tenant, seller));
    }

    [Fact]
    public async Task Ceo_With_Explicit_Deny_Blocked_By_First_Layer()
    {
        // Birinci qat: rol defoltunun üstündə explicit DENY flag qatını bloklayır.
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Deny, GrantedBy: ceo.Id));
        var uc = MakeUc();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.RestorePointsAsync(Tenant, ceo));
    }

    [Fact]
    public async Task Ceo_With_Flag_Can_List()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var uc = MakeUc();
        var points = await uc.RestorePointsAsync(Tenant, ceo);
        Assert.Empty(points);
    }

    [Fact]
    public async Task Restore_Writes_Two_Audit_Rows()
    {
        // Bərpa uğursuz olsa belə «kim bu düyməni basdı?» sualı cavablanmalıdır — «requested» sətri ƏVVƏLDƏ yazılır.
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var audit = new RecordingAudit();
        var uc = new BackupAccessUseCase(new StubCatalog(), new StubOps(), new FixedClock(T0), audit);
        var record = new BackupRecord(Guid.NewGuid(), Tenant, "s3://bucket/k", 1024, "sha256:abc",
            BackupType.Nightly, T0, retentionDays: 30);

        await uc.RestoreAsync(Tenant, ceo, record, "postgres://target", "TƏSDİQ EDİRƏM");
        Assert.Equal(2, audit.Entries.Count);
        Assert.Equal("backup.restore_requested", audit.Entries[0].Action);
        Assert.Equal("backup.restore_completed", audit.Entries[1].Action);
    }

    [Fact]
    public async Task Create_Now_Yields_Manual_Backup_Type()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManageBackups, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var ops = new StubOps();
        var uc = new BackupAccessUseCase(new StubCatalog(), ops, new FixedClock(T0), new RecordingAudit());
        await uc.CreateNowAsync(Tenant, ceo);
        Assert.Equal(BackupType.Manual, ops.LastRequestedType);
    }

    private static BackupAccessUseCase MakeUc() =>
        new(new StubCatalog(), new StubOps(), new FixedClock(T0), new RecordingAudit());

    private sealed class StubCatalog : IBackupCatalog
    {
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid t, int lim, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(Array.Empty<BackupRecord>());
    }

    private sealed class StubOps : IBackupOperations
    {
        public BackupType? LastRequestedType { get; private set; }
        public Task<BackupRecord> CreateAsync(Guid t, BackupType type, CancellationToken ct = default)
        {
            LastRequestedType = type;
            return Task.FromResult(new BackupRecord(Guid.NewGuid(), t, "s3://k", 1, "sha256:x", type, T0, 30));
        }
        public Task RestoreAsync(BackupRecord r, string dsn, string conf, Guid actor, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
