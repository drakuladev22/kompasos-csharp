#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Licensing;
using KompasOS.Core.Application.WhatsNew;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Licensing;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Domain.WhatsNew;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class Batch1RegressionTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor  = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Target = new("33333333-3333-3333-3333-333333333333");

    public static IEnumerable<object[]> CameraOnlyGrantCases()
    {
        var cameraOnly = new[]
        {
            Permission.CanPublishFines,
            Permission.CanOverrideReturnTime,
            Permission.CanVerifyReturns,
            Permission.CanResolveSyncConflicts,
            Permission.CanApproveDualControlOverride,
            Permission.CanIssueFines,
        };
        foreach (var perm in cameraOnly)
        {
            yield return new object[] { perm, SystemRole.StoreManager };
            yield return new object[] { perm, SystemRole.Seller };
        }
    }

    [Theory]
    [MemberData(nameof(CameraOnlyGrantCases))]
    public void CameraOnly_Flags_Denied_For_StoreManager_And_Seller(Permission perm, SystemRole target)
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, Actor, target, Target, perm);
        Assert.False(d.IsAllowed);
        // K-05: sebeb kodu "CameraOnly" -> "AntiFraud". Qadaganin OZU deyismedi
        // (magaza-pilleli rol hele de redd olunur); yalniz ad duzeldildi, cunki
        // "CameraOnly" indi AYRI bir qaydadir: "yalniz kamera rolunda ola biler".
        Assert.Equal("AntiFraud", d.ReasonCode);
    }

    [Fact]
    public void AntiFraud_Set_Includes_All_AntiFraud_Flags()
    {
        // K-05: evvel bu test `CameraOnlyPermissions`-a baxirdi ve SEHV semantikani
        // KILIDLEYIRDI -- `can_publish_fines` ile `can_resolve_sync_conflicts` orada
        // olmamalidir: canli `permission_flags` cedvelinde onlar
        // `excludes_camera_role = true`-dur, yeni kamera rolundan QADAGANDIR.
        Assert.Contains(Permission.CanPublishFines,               PermissionCatalog.AntiFraudPermissions);
        Assert.Contains(Permission.CanOverrideReturnTime,         PermissionCatalog.AntiFraudPermissions);
        Assert.Contains(Permission.CanVerifyReturns,              PermissionCatalog.AntiFraudPermissions);
        Assert.Contains(Permission.CanResolveSyncConflicts,       PermissionCatalog.AntiFraudPermissions);
        Assert.Contains(Permission.CanApproveDualControlOverride, PermissionCatalog.AntiFraudPermissions);
        Assert.Contains(Permission.CanIssueFines,                 PermissionCatalog.AntiFraudPermissions);
    }

    [Theory]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.Seller)]
    public void StoreManager_And_Seller_Defaults_Contain_No_CameraOnly_Flag(SystemRole role)
    {
        var defaults = PermissionCatalog.DefaultsByRole[role];
        var leaked = defaults.Intersect(PermissionCatalog.CameraOnlyPermissions).ToArray();
        Assert.Empty(leaked);
    }

    [Fact]
    public async Task FineReview_Reject_Propagates_Audit_Exception()
    {
        var fine = MakePendingFine();
        var repo = new InMemoryFineRepo();
        repo.Saved[fine.Id] = fine;
        var throwingAudit = new ThrowingAudit();
        var uc = new FineReviewUseCase(
            repo, new AlwaysAllowPermissions(), new FixedClock(),
            new NoopDispatcher(), throwingAudit, new TunableSystemLimits());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.RejectAsync(Tenant, Actor, fine.Id, "kifayet qeder uzun sebeb"));
        Assert.True(throwingAudit.WasCalled);
    }

    [Fact]
    public async Task FineReview_Approve_Propagates_Audit_Exception()
    {
        var fine = MakePendingFine();
        var repo = new InMemoryFineRepo();
        repo.Saved[fine.Id] = fine;
        var throwingAudit = new ThrowingAudit();
        var uc = new FineReviewUseCase(
            repo, new AlwaysAllowPermissions(), new FixedClock(),
            new NoopDispatcher(), throwingAudit, new TunableSystemLimits());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Tenant, Actor, fine.Id));
    }

    [Fact]
    public async Task LicenseStatus_ConcurrentGets_DoesNotCrash_ReturnsConsistent()
    {
        var expires = DateTimeOffset.UtcNow.AddDays(30);
        var repo = new CountingLicenseRepo(new LicenseTenantRecord(Tenant, expires, 7, false, null));
        var uc = new LicenseStatusUseCase(repo, new FixedClock(), new NoopAudit());

        var tasks = Enumerable.Range(0, 64).Select(_ => Task.Run(async () =>
            await uc.GetStatusAsync(Tenant))).ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, s => Assert.Equal(Tenant, s.TenantId));
        Assert.All(results, s => Assert.Equal(results[0].State, s.State));
        Assert.True(repo.GetCallCount <= 64);
    }

    [Fact]
    public async Task LicenseStatus_UntrustedClock_NoCache_Throws_DoesNotSilentlyReturnActive()
    {
        var expires = DateTimeOffset.UtcNow.AddDays(-1);
        var repo = new CountingLicenseRepo(new LicenseTenantRecord(Tenant, expires, 0, false, null));
        var uc = new LicenseStatusUseCase(repo, new FixedClock(trust: TimeTrustLevel.Untrusted), new NoopAudit());

        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.GetStatusAsync(Tenant));
    }

    [Fact]
    public async Task WhatsNew_Dismiss_UntrustedClock_Throws()
    {
        var repo = new InMemoryWhatsNewRepo();
        var entry = new WhatsNewEntry(
            Guid.NewGuid(), Tenant, Actor, "v1.0", "Salam", "Uzun kifayet qeder metn",
            Array.Empty<SystemRole>(), DateTimeOffset.UtcNow);
        await repo.SaveAsync(entry);
        var uc = new WhatsNewUseCase(repo, new FixedClock(trust: TimeTrustLevel.Untrusted),
            new NoopDispatcher(), new NoopAudit(), new AlwaysAllowPermissions());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.DismissAsync(Tenant, entry.Id, Actor));
    }

    /// <summary>
    /// #61 — qapı ARTIQ ROL DEYİL, BAYRAQDIR (<c>can_publish_whats_new</c>).
    ///
    /// <para>
    /// Əvvəl kod sərt <c>actorRole != Root</c> yoxlayırdı, halbuki kataloq həmin bayrağı
    /// Root VƏ CEO-ya verir — yəni bayraq mənasız idi və kataloq yalan danışırdı. Testin
    /// niyyəti dəyişməyib: <b>icazəsiz aktor rədd edilir VƏ audit sətri yazılır</b>.
    /// </para>
    /// </summary>
    [Fact]
    public async Task WhatsNew_Publish_Icazesiz_Aktor_Rədd_Edilir_Ve_Audit_Yazilir()
    {
        var repo = new InMemoryWhatsNewRepo();
        var audit = new RecordingAudit();
        var uc = new WhatsNewUseCase(
            repo, new FixedClock(), new NoopDispatcher(), audit, new DenyAllPermissions());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.PublishAsync(Tenant, Actor, SystemRole.HrAdmin, "v1.0", "Salam", "Uzun kifayet qeder metn"));
        Assert.Contains(audit.Written, e => e.action == "whatsnew.publish.denied");
    }

    /// <summary>Bayraq VARSA rol fərqi maneə deyil — CEO da nəşr edə bilir (kataloq belə deyir).</summary>
    [Fact]
    public async Task WhatsNew_Publish_Bayraq_Varsa_Root_Olmayan_Aktor_Da_Nesr_Edir()
    {
        var repo = new InMemoryWhatsNewRepo();
        var uc = new WhatsNewUseCase(
            repo, new FixedClock(), new NoopDispatcher(), new NoopAudit(), new AlwaysAllowPermissions());

        var entry = await uc.PublishAsync(
            Tenant, Actor, SystemRole.Ceo, "v1.0", "Salam", "Uzun kifayet qeder metn");

        Assert.Equal("v1.0", entry.VersionLabel);
    }

    /// <summary>Hər şeyə «yox» deyən qoşqu — icazə qapısının həqiqətən işlədiyini sübut edir.</summary>
    private sealed class DenyAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public void Fine_HasOpenAppeal_Blocks_Export_M6_Regression()
    {
        var fine = MakePendingFine();
        fine.Publish(Actor, DateTimeOffset.UtcNow, appealWindowHours: 72);
        fine.MarkAppealOpened();

        var later = DateTimeOffset.UtcNow.AddHours(80);
        Assert.False(fine.IsExportable(later));
        Assert.True(fine.HasOpenAppeal);
    }

    [Fact]
    public async Task FineReview_Approve_HappyPath_DoesNotThrowNotImplemented()
    {
        var fine = MakePendingFine();
        var repo = new InMemoryFineRepo();
        repo.Saved[fine.Id] = fine;
        var uc = new FineReviewUseCase(
            repo, new AlwaysAllowPermissions(), new FixedClock(),
            new NoopDispatcher(), new NoopAudit(), new TunableSystemLimits());

        var result = await uc.ApproveAsync(Tenant, Actor, fine.Id);
        Assert.Equal(FineStatus.Published, result.Status);
    }

    private static Fine MakePendingFine()
    {
        return Fine.Issue(
            Guid.NewGuid(), Tenant, Actor, Target, FineSource.AutoDelay,
            new Money(15m), new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            leaveRequestId: Guid.NewGuid(), idempotencyKey: Guid.NewGuid());
    }

    private sealed class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(id, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Saved[fine.Id] = fine;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryWhatsNewRepo : IWhatsNewRepository
    {
        private readonly ConcurrentDictionary<Guid, WhatsNewEntry> _entries = new();
        public Task SaveAsync(WhatsNewEntry entry, CancellationToken ct = default)
        {
            _entries[entry.Id] = entry;
            return Task.CompletedTask;
        }
        public Task<WhatsNewEntry?> GetByIdAsync(Guid tenant, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_entries.TryGetValue(id, out var e) ? e : null);
        public Task<IReadOnlyList<WhatsNewEntry>> ListActiveAsync(Guid tenant, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WhatsNewEntry>>(_entries.Values.ToList());
        public Task SaveDismissalAsync(Guid t, Guid e, Guid emp, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task<IReadOnlySet<Guid>> GetDismissedEntryIdsAsync(Guid t, Guid emp, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    }

    private sealed class CountingLicenseRepo : ILicenseTenantRepository
    {
        private readonly LicenseTenantRecord _record;
        private int _count;
        public int GetCallCount => _count;
        public CountingLicenseRepo(LicenseTenantRecord record) => _record = record;
        public Task<LicenseTenantRecord?> GetAsync(Guid tenant, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _count);
            return Task.FromResult<LicenseTenantRecord?>(_record);
        }
    }

    private sealed class AlwaysAllowPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset? now = null, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        {
            _now = now ?? new DateTimeOffset(2026, 3, 5, 10, 0, 0, TimeSpan.Zero);
            _trust = trust;
        }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ThrowingAudit : IAuditLog
    {
        public bool WasCalled { get; private set; }
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            WasCalled = true;
            throw new InvalidOperationException("Audit yazila bilmedi.");
        }
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<(string action, Guid? subject)> Written { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Written.Add((action, subjectId));
            return Task.CompletedTask;
        }
    }
}
