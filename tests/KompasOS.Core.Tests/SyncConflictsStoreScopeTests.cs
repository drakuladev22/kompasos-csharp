using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SyncConflicts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 12 D6: SyncConflictsUseCase StoreScope integration (defense-in-depth).
// CanResolveSyncConflicts CameraOnly-dir — Store Manager onsuz da daşımır; scope
// yoxlaması ÜÇÜNCÜ qat: gələcək çoxmağazalı konfliktlər üçün struktur zəmanət.
#pragma warning disable CS0618

public class SyncConflictsStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d602");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d602");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d602");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d602");

    [Fact]
    public async Task AllStores_HR_mağazalı_konflikt_həll_edir()
    {
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("fines");
        repo.Add(conflict);
        var uc = MakeUc(repo);
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var res = await uc.ResolveAsync(scope, ManagerStore,
            Tenant, Actor, conflict.Id, ConflictResolution.KeptRemote, "AllStores HR həll etdi");

        Assert.Equal("REMOTE", res.AppliedVersion);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_konfliktini_həll_edir()
    {
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("fines");
        repo.Add(conflict);
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var res = await uc.ResolveAsync(scope, ManagerStore,
            Tenant, Actor, conflict.Id, ConflictResolution.KeptRemote, "öz mağazam üçün həll");

        Assert.Equal("REMOTE", res.AppliedVersion);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_konfliktini_həll_edə_bilməz()
    {
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("fines");
        repo.Add(conflict);
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ResolveAsync(scope, OtherStore,
                Tenant, Actor, conflict.Id, ConflictResolution.KeptRemote, "başqa mağaza üçün həll cəhdi"));

        Assert.Equal("sync_conflict.resolve", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task ConflictStoreId_null_yalnız_tenant_yoxlanır_scope_keçir()
    {
        // Konflikt tenant-səviyyəlidir (system_limits, work_modes) — mağaza konteksti yoxdur.
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("system_limits");
        repo.Add(conflict);
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var res = await uc.ResolveAsync(scope, conflictStoreId: null,
            Tenant, Actor, conflict.Id, ConflictResolution.KeptRemote, "tenant-səviyyəli konflikt");

        Assert.Equal("REMOTE", res.AppliedVersion);
    }

    private static SyncConflict MakeConflict(string table) =>
        new(
            conflictId: Guid.NewGuid(),
            tenantId: Tenant,
            tableName: table,
            recordId: "REC-1",
            localVersion: new Dictionary<string, object?> { ["status"] = "APPROVED" },
            remoteVersion: new Dictionary<string, object?> { ["status"] = "PENDING" },
            detectedAt: new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero));

    private static SyncConflictsUseCase MakeUc(ISyncConflictRepository repo) =>
        new(repo, FakePerms.WithFlag(Permission.CanResolveSyncConflicts), new FakeClock(), new NoopAudit());

    private sealed class InMemoryRepo : ISyncConflictRepository
    {
        private readonly ConcurrentDictionary<Guid, SyncConflict> _items = new();
        public void Add(SyncConflict c) => _items[c.Id] = c;
        public Task<SyncConflict?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(id, out var v) ? v : null);
        public Task<IReadOnlyList<SyncConflict>> ListOpenAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SyncConflict>>(new List<SyncConflict>(_items.Values));
        public Task<int> OpenCountAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_items.Count);
        public Task<bool> ResolveAsync(Guid id, ConflictResolution r, Guid by, DateTimeOffset at, string note, CancellationToken ct = default) =>
            Task.FromResult(true);
        public Task<int> ApplyLocalVersionAsync(string t, string r, IReadOnlyDictionary<string, object?> v, CancellationToken ct = default) =>
            Task.FromResult(1);
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _g;
        private FakePerms(HashSet<Permission> g) => _g = g;
        public static FakePerms WithFlag(Permission p) => new(new HashSet<Permission> { p });
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) =>
            Task.FromResult(_g.Contains(PermissionCatalog.FromDbKey(key)));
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

#pragma warning restore CS0618
