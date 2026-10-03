#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC Faza 4 — <see cref="PosThresholdUseCase"/>.
/// Kritik invariantlar: (1) səlahiyyət; (2) self-escalation qadağası;
/// (3) strict iyerarxiya (bərabər pilləyə də qadağandır); (4) revoke soft-delete.
/// </summary>
public class PosThresholdUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Seller = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherRoot = new("44444444-4444-4444-4444-444444444444");

    [Fact]
    public async Task Set_Blocked_Without_Permission()
    {
        var uc = MakeUc(canManage: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SetThresholdAsync(Tenant, Root, Seller, 10m, false, false, null));
    }

    [Fact]
    public async Task Set_Blocked_When_Self_Escalation()
    {
        var uc = MakeUc(canManage: true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SetThresholdAsync(Tenant, Root, Root, 10m, false, false, null));
    }

    [Fact]
    public async Task Set_Blocked_When_Same_Level_Actor()
    {
        // Strict Hierarchy Guard — bərabər pilləyə DƏ qadağandır.
        var uc = MakeUc(canManage: true, rolesByEmp: new Dictionary<Guid, SystemRole>
        {
            [Root] = SystemRole.Root,
            [OtherRoot] = SystemRole.Root,
        });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SetThresholdAsync(Tenant, Root, OtherRoot, 10m, false, false, null));
    }

    [Fact]
    public async Task Set_Then_Get_Returns_Same_Values()
    {
        var repo = new InMemoryRepo();
        var uc = MakeUc(canManage: true, repo: repo);
        var saved = await uc.SetThresholdAsync(Tenant, Root, Seller, 15m, true, false, "təsdiqləndi");
        Assert.Equal(15m, saved.MaxDiscountPct);
        Assert.True(saved.CanVoid);
        Assert.False(saved.CanRefund);

        var got = await uc.GetThresholdAsync(Tenant, Root, Seller);
        Assert.NotNull(got);
        Assert.Equal(15m, got!.MaxDiscountPct);
    }

    [Fact]
    public async Task Set_Above_Ceiling_Throws()
    {
        var uc = MakeUc(canManage: true);
        // ceilingPct = 10 → 15% həddi aşır.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.SetThresholdAsync(Tenant, Root, Seller, 15m, false, false, null, ceilingPct: 10m));
    }

    [Fact]
    public async Task Revoke_Is_Soft_Delete_Sets_IsActive_False()
    {
        var repo = new InMemoryRepo();
        var uc = MakeUc(canManage: true, repo: repo);
        await uc.SetThresholdAsync(Tenant, Root, Seller, 15m, true, false, "izah");
        var revoked = await uc.RevokeThresholdAsync(Tenant, Root, Seller);
        Assert.False(revoked.IsActive);
        Assert.NotNull(revoked.DeactivatedAt);

        // Sətir HƏLƏ də repo-dadır.
        var got = await uc.GetThresholdAsync(Tenant, Root, Seller);
        Assert.NotNull(got);
        Assert.False(got!.IsActive);
    }

    [Fact]
    public async Task Revoke_When_Not_Present_Throws()
    {
        var uc = MakeUc(canManage: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.RevokeThresholdAsync(Tenant, Root, Seller));
    }

    /// <summary>
    /// Canlı QA (2026-10-03) — «POS hədləri» ekranı HƏR işçi üçün ayrıca oxu edirdi (icazə + hədd
    /// = 2 sorğu × N işçi, uzaq pooler-lə ekran 15 s-də yüklənmədi; icazəsiz aktorda isə hər işçi
    /// üçün ayrıca «denied» audit sətri). Hədlər BİR oxu ilə gəlməli, icazə BİR dəfə yoxlanmalıdır.
    /// </summary>
    [Fact]
    public async Task Reading_Many_Thresholds_Checks_Permission_Once_And_Reads_In_One_Call()
    {
        var repo = new InMemoryRepo();
        var perms = FakePerms.WithFlag(Permission.CanManagePosThresholds);
        var uc = MakeUc(canManage: true, repo: repo, perms: perms);
#pragma warning disable CS0618 // test: köhnə (StoreScope-suz) yazı overload-u
        await uc.SetThresholdAsync(Tenant, Root, Seller, 12m, false, false, null);
#pragma warning restore CS0618
        perms.Checks = 0;
        var singleReadsAfterSetup = repo.SingleReads;   // yazı mövcud həddi tək-işçi oxusu ilə yoxlayır

        var result = await uc.GetThresholdsAsync(Tenant, Root, new[] { Seller, OtherRoot });

        Assert.Equal(1, perms.Checks);
        Assert.Equal(singleReadsAfterSetup, repo.SingleReads);
        Assert.Equal(1, repo.BatchReads);
        Assert.Equal(12m, result[Seller].MaxDiscountPct);
        Assert.False(result.ContainsKey(OtherRoot));
    }

    [Fact]
    public async Task Reading_Many_Thresholds_Without_Permission_Is_Denied_Once()
    {
        var uc = MakeUc(canManage: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.GetThresholdsAsync(Tenant, Root, new[] { Seller, OtherRoot }));
    }

    private static PosThresholdUseCase MakeUc(
        bool canManage, IPosThresholdRepository? repo = null,
        Dictionary<Guid, SystemRole>? rolesByEmp = null, IPermissionService? perms = null)
    {
        var roles = rolesByEmp ?? new Dictionary<Guid, SystemRole>
        {
            [Root] = SystemRole.Root,
            [Seller] = SystemRole.Seller,
            [OtherRoot] = SystemRole.Root,
        };
        perms ??= canManage ? FakePerms.WithFlag(Permission.CanManagePosThresholds) : FakePerms.None();
        return new PosThresholdUseCase(
            repo ?? new InMemoryRepo(),
            perms,
            new FakeRoleLookup(roles),
            new FakeClock(),
            new NoopAudit());
    }

    private sealed class InMemoryRepo : IPosThresholdRepository
    {
        private readonly ConcurrentDictionary<(Guid, Guid), PosPermissionThreshold> _store = new();
        public int SingleReads { get; private set; }
        public int BatchReads { get; private set; }

        public Task<PosPermissionThreshold?> GetForEmployeeAsync(Guid tenantId, Guid empId, CancellationToken ct = default)
        {
            SingleReads++;
            return Task.FromResult(_store.TryGetValue((tenantId, empId), out var v) ? v : null);
        }

        public Task<IReadOnlyDictionary<Guid, PosPermissionThreshold>> GetForEmployeesAsync(
            TenantScope tenantScope, IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
        {
            BatchReads++;
            return Task.FromResult<IReadOnlyDictionary<Guid, PosPermissionThreshold>>(employeeIds
                .Where(id => _store.ContainsKey((tenantScope.TenantId, id)))
                .ToDictionary(id => id, id => _store[(tenantScope.TenantId, id)]));
        }
        public Task SaveAsync(PosPermissionThreshold t, CancellationToken ct = default)
        { _store[(t.TenantId, t.EmployeeId)] = t; return Task.CompletedTask; }
    }

    private sealed class FakeRoleLookup : IPosThresholdRoleLookup
    {
        private readonly Dictionary<Guid, SystemRole> _roles;
        public FakeRoleLookup(Dictionary<Guid, SystemRole> roles) => _roles = roles;
        public Task<SystemRole?> GetRoleAsync(Guid empId, CancellationToken ct = default) =>
            Task.FromResult<SystemRole?>(_roles.TryGetValue(empId, out var r) ? r : null);
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _granted;
        private FakePerms(HashSet<Permission> g) => _granted = g;
        public static FakePerms None() => new(new HashSet<Permission>());
        public static FakePerms WithFlag(Permission p) => new(new HashSet<Permission> { p });
        public int Checks { get; set; }
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default)
        {
            Checks++;
            return Task.FromResult(_granted.Contains(PermissionCatalog.FromDbKey(key)));
        }
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
