using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 4 — üç kataloqun idarəetməsi (<see cref="CatalogManagementUseCase"/>).
/// <b>Kritik invariantlar:</b>
/// (1) hər üç səlahiyyət AYRI yoxlanılır (birinin var olması digərini implisit vermir);
/// (2) yalnız <c>Deactivate</c> — fiziki silmə yoxdur (audit izi qırılmasın);
/// (3) deaktiv <c>FineType</c> yeni cərimədə seçilə bilməz (anti-fraud).
/// </summary>
public class CatalogManagementUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task SaveWorkMode_Blocked_When_Missing_Permission()
    {
        var uc = MakeUc(new FakePerms(has: p => false));
        var wm = new WorkMode(Guid.NewGuid(), Tenant, "Səhər", "09:00–18:00");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.SaveWorkModeAsync(Actor, wm));
    }

    [Fact]
    public async Task FineType_Permission_Does_Not_Grant_WorkMode_Access()
    {
        // Üç səlahiyyət AYRIDIR — birini vermək digərini vermir.
        var uc = MakeUc(new FakePerms(has: p => p == Permission.CanManageFineTypes));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SaveWorkModeAsync(Actor, new WorkMode(Guid.NewGuid(), Tenant, "A", "s")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SaveLeaveTypeAsync(Actor, new LeaveTypeCatalogItem(Guid.NewGuid(), Tenant, "Nahar", 60)));
        // Fine type isə keçir.
        var saved = await uc.SaveFineTypeAsync(Actor, new FineTypeCatalogItem(Guid.NewGuid(), Tenant, "Gecikmə", new Money(20m)));
        Assert.NotNull(saved);
    }

    [Fact]
    public async Task List_For_Selection_Does_Not_Require_Permission()
    {
        var uc = MakeUc(new FakePerms(has: p => false));
        // Operatorun cərimə ekranı — icazə yoxlanmır (əks halda dropdown boş qalardı).
        var items = await uc.ListFineTypesForSelectionAsync(Tenant);
        Assert.NotNull(items);
    }

    [Fact]
    public async Task Deactivate_FineType_Then_AmountForNewFine_Throws()
    {
        var repo = new InMemoryCatalogRepo();
        var uc = new CatalogManagementUseCase(repo, new FakePerms(has: _ => true), new NoopAudit());
        var entry = new FineTypeCatalogItem(Guid.NewGuid(), Tenant, "Geyim", new Money(30m));
        await uc.SaveFineTypeAsync(Actor, entry);
        await uc.DeactivateFineTypeAsync(Actor, entry.Id);

        // Anti-fraud — deaktiv növ yeni cəriməyə düşməməlidir.
        Assert.Throws<InvalidOperationException>(() => entry.AmountForNewFine());
    }

    [Fact]
    public async Task Deactivate_Does_Not_Physically_Delete()
    {
        var repo = new InMemoryCatalogRepo();
        var uc = new CatalogManagementUseCase(repo, new FakePerms(has: _ => true), new NoopAudit());
        var entry = new LeaveTypeCatalogItem(Guid.NewGuid(), Tenant, "Nahar", 60);
        await uc.SaveLeaveTypeAsync(Actor, entry);
        await uc.DeactivateLeaveTypeAsync(Actor, entry.Id);

        // Sətir QALIR (yalnız IsActive=false); management siyahısı hələ də görür.
        var all = await uc.ListLeaveTypesForManagementAsync(Actor, Tenant);
        Assert.Single(all);
        Assert.False(all.Single().IsActive);
    }

    private static CatalogManagementUseCase MakeUc(FakePerms perms) =>
        new(new InMemoryCatalogRepo(), perms, new NoopAudit());

    private sealed class InMemoryCatalogRepo : ICatalogRepository
    {
        private readonly ConcurrentDictionary<Guid, WorkMode> _wm = new();
        private readonly ConcurrentDictionary<Guid, FineTypeCatalogItem> _ft = new();
        private readonly ConcurrentDictionary<Guid, LeaveTypeCatalogItem> _lt = new();

        public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_wm.TryGetValue(id, out var x) ? x : null);
        public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkMode>>(_wm.Values.Where(x => x.TenantId == tenantId && (includeInactive || x.IsActive)).ToList());
        public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default) { _wm[entry.Id] = entry; return Task.CompletedTask; }

        public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_ft.TryGetValue(id, out var x) ? x : null);
        public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<FineTypeCatalogItem>>(_ft.Values.Where(x => x.TenantId == tenantId && (includeInactive || x.IsActive)).ToList());
        public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default) { _ft[entry.Id] = entry; return Task.CompletedTask; }

        public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_lt.TryGetValue(id, out var x) ? x : null);
        public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LeaveTypeCatalogItem>>(_lt.Values.Where(x => x.TenantId == tenantId && (includeInactive || x.IsActive)).ToList());
        public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default) { _lt[entry.Id] = entry; return Task.CompletedTask; }
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly Func<Permission, bool> _has;
        public FakePerms(Func<Permission, bool> has) => _has = has;
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
        {
            var perm = PermissionCatalog.FromDbKey(permissionKey);
            return Task.FromResult(_has(perm));
        }
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
