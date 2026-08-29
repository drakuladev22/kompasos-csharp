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

    private static PosThresholdUseCase MakeUc(
        bool canManage, IPosThresholdRepository? repo = null,
        Dictionary<Guid, SystemRole>? rolesByEmp = null)
    {
        var roles = rolesByEmp ?? new Dictionary<Guid, SystemRole>
        {
            [Root] = SystemRole.Root,
            [Seller] = SystemRole.Seller,
            [OtherRoot] = SystemRole.Root,
        };
        var perms = canManage ? FakePerms.WithFlag(Permission.CanManagePosThresholds) : FakePerms.None();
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
        public Task<PosPermissionThreshold?> GetForEmployeeAsync(Guid tenantId, Guid empId, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue((tenantId, empId), out var v) ? v : null);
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
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains(PermissionCatalog.FromDbKey(key)));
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
