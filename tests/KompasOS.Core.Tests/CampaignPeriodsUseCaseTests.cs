using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Campaigns;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC v2 Faza 6.4 — <see cref="CampaignPeriodsUseCase"/>.
/// Kritik invariantlar: (1) səlahiyyət tələb olunur, (2) tarix qaydası (end&gt;=start),
/// (3) ad minimum uzunluğu, (4) deactivate soft-delete-dir.
/// </summary>
public class CampaignPeriodsUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Create_Requires_Permission()
    {
        var uc = MakeUc(canManage: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.CreatePeriodAsync(Tenant, Actor, "Yay-2026", new DateOnly(2026, 6, 1), new DateOnly(2026, 8, 31)));
    }

    [Fact]
    public async Task Create_Rejects_Short_Name()
    {
        var uc = MakeUc(canManage: true);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            uc.CreatePeriodAsync(Tenant, Actor, "A", new DateOnly(2026, 6, 1), new DateOnly(2026, 8, 31)));
    }

    [Fact]
    public async Task Create_Rejects_End_Before_Start()
    {
        var uc = MakeUc(canManage: true);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            uc.CreatePeriodAsync(Tenant, Actor, "Yay-2026", new DateOnly(2026, 8, 1), new DateOnly(2026, 7, 1)));
    }

    [Fact]
    public async Task Deactivate_Is_Soft_Delete_Period_Still_Listed()
    {
        var repo = new InMemoryRepo();
        var uc = new CampaignPeriodsUseCase(repo, FakePerms.WithFlag(Permission.CanManageCampaignPeriods),
            new FakeClock(), new NoopAudit());
        var period = await uc.CreatePeriodAsync(Tenant, Actor, "Yay-2026",
            new DateOnly(2026, 6, 1), new DateOnly(2026, 8, 31));
        await uc.DeactivatePeriodAsync(Tenant, Actor, period.Id);

        var listed = await uc.ListPeriodsAsync(Tenant, Actor);
        Assert.Single(listed);
        Assert.False(listed.Single().IsActive);
    }

    [Fact]
    public async Task Deactivate_Unknown_Period_Throws()
    {
        var uc = MakeUc(canManage: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.DeactivatePeriodAsync(Tenant, Actor, Guid.NewGuid()));
    }

    private static CampaignPeriodsUseCase MakeUc(bool canManage)
    {
        var perms = canManage
            ? FakePerms.WithFlag(Permission.CanManageCampaignPeriods)
            : FakePerms.None();
        return new CampaignPeriodsUseCase(new InMemoryRepo(), perms, new FakeClock(), new NoopAudit());
    }

    private sealed class InMemoryRepo : ICampaignPeriodRepository
    {
        private readonly ConcurrentDictionary<Guid, CampaignPeriod> _store = new();
        public Task<CampaignPeriod?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue(id, out var p) ? p : null);
        public Task<IReadOnlyList<CampaignPeriod>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CampaignPeriod>>(_store.Values.Where(p => p.TenantId == tenantId && (includeInactive || p.IsActive)).ToList());
        public Task SaveAsync(CampaignPeriod p, CancellationToken ct = default) { _store[p.Id] = p; return Task.CompletedTask; }
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _granted;
        private FakePerms(HashSet<Permission> granted) => _granted = granted;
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
