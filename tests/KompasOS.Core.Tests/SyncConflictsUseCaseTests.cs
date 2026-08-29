#pragma warning disable CS0618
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

/// <summary>
/// SPEC bölmə 5 — <see cref="SyncConflictsUseCase"/>.
/// Kritik invariantlar:
/// (1) can_resolve_sync_conflicts səlahiyyəti tələb olunur;
/// (2) qeyd minimum uzunluğu;
/// (3) audit_logs cədvəlinə KeptLocal tətbiq edilə bilməz (append-only);
/// (4) sahiblənmə yarışını udan çağırış «bağlıdır» xətası alır;
/// (5) applyLocalVersion 0 qaytararsa istisna atılır (məlumat bütövlüyü).
/// </summary>
public class SyncConflictsUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Resolve_Blocked_Without_Permission()
    {
        var uc = MakeUc(canResolve: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.ResolveAsync(Tenant, Actor, Guid.NewGuid(),
                ConflictResolution.KeptRemote, "qeyd yazıldı"));
    }

    [Fact]
    public async Task Resolve_Rejects_Short_Note()
    {
        var uc = MakeUc(canResolve: true);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            uc.ResolveAsync(Tenant, Actor, Guid.NewGuid(),
                ConflictResolution.KeptRemote, "qs"));
    }

    [Fact]
    public async Task Resolve_KeptLocal_On_AppendOnly_Throws()
    {
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("audit_logs");
        repo.Add(conflict);
        var uc = MakeUc(canResolve: true, repo: repo);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ResolveAsync(Tenant, Actor, conflict.Id,
                ConflictResolution.KeptLocal, "yerli saxlanılsın"));
    }

    [Fact]
    public async Task Resolve_KeptRemote_Does_Not_Write_Target()
    {
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("fines");
        repo.Add(conflict);
        var uc = MakeUc(canResolve: true, repo: repo);

        var res = await uc.ResolveAsync(Tenant, Actor, conflict.Id,
            ConflictResolution.KeptRemote, "bulud versiyası saxlanılsın");

        Assert.Equal("REMOTE", res.AppliedVersion);
        Assert.Equal(0, res.TargetRowsWritten);
        Assert.False(res.ManualCorrectionRequired);
    }

    [Fact]
    public async Task Resolve_KeptLocal_Writes_Target()
    {
        var repo = new InMemoryRepo(applyReturnsRows: 1);
        var conflict = MakeConflict("leave_requests");
        repo.Add(conflict);
        var uc = MakeUc(canResolve: true, repo: repo);

        var res = await uc.ResolveAsync(Tenant, Actor, conflict.Id,
            ConflictResolution.KeptLocal, "yerli versiya faktikidir");

        Assert.Equal("LOCAL", res.AppliedVersion);
        Assert.Equal(1, res.TargetRowsWritten);
    }

    [Fact]
    public async Task Resolve_KeptLocal_ApplyReturnsZero_Throws()
    {
        // Sətir tapılmadı → tranzaksiya geri qayıtmalıdır.
        var repo = new InMemoryRepo(applyReturnsRows: 0);
        var conflict = MakeConflict("fines");
        repo.Add(conflict);
        var uc = MakeUc(canResolve: true, repo: repo);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ResolveAsync(Tenant, Actor, conflict.Id,
                ConflictResolution.KeptLocal, "yerli versiya faktikidir"));
    }

    [Fact]
    public async Task Resolve_When_Already_Claimed_By_Other_Throws()
    {
        var repo = new InMemoryRepo(resolveReturns: false);
        var conflict = MakeConflict("fines");
        repo.Add(conflict);
        var uc = MakeUc(canResolve: true, repo: repo);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ResolveAsync(Tenant, Actor, conflict.Id,
                ConflictResolution.KeptRemote, "iki HR yarışında ikinci"));
    }

    [Fact]
    public async Task Merged_Marks_ManualCorrectionRequired()
    {
        var repo = new InMemoryRepo();
        var conflict = MakeConflict("leave_requests");
        repo.Add(conflict);
        var uc = MakeUc(canResolve: true, repo: repo);

        var res = await uc.ResolveAsync(Tenant, Actor, conflict.Id,
            ConflictResolution.Merged, "əl ilə birləşdiriləcək");

        Assert.True(res.ManualCorrectionRequired);
        Assert.Equal("REMOTE", res.AppliedVersion);
    }

    [Fact]
    public async Task Inbox_Puts_Audit_Critical_First()
    {
        var repo = new InMemoryRepo();
        var t0 = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        repo.Add(MakeConflict("employees", t0)); // non-critical, ilk detected
        repo.Add(MakeConflict("fines", t0.AddHours(1))); // audit-critical, ikinci detected
        var uc = MakeUc(canResolve: true, repo: repo);

        var inbox = await uc.InboxAsync(Tenant, Actor);
        Assert.Equal(2, inbox.Count);
        Assert.Equal("fines", inbox[0].TableName);
    }

    private static SyncConflict MakeConflict(string table, DateTimeOffset? at = null) =>
        new(
            conflictId: Guid.NewGuid(),
            tenantId: Tenant,
            tableName: table,
            recordId: "REC-1",
            localVersion: new Dictionary<string, object?> { ["status"] = "APPROVED" },
            remoteVersion: new Dictionary<string, object?> { ["status"] = "PENDING" },
            detectedAt: at ?? new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero));

    private static SyncConflictsUseCase MakeUc(bool canResolve, ISyncConflictRepository? repo = null)
    {
        var perms = canResolve ? FakePerms.WithFlag(Permission.CanResolveSyncConflicts) : FakePerms.None();
        return new SyncConflictsUseCase(repo ?? new InMemoryRepo(), perms, new FakeClock(), new NoopAudit());
    }

    private sealed class InMemoryRepo : ISyncConflictRepository
    {
        private readonly ConcurrentDictionary<Guid, SyncConflict> _items = new();
        private readonly bool _resolveReturns;
        private readonly int _applyReturnsRows;

        public InMemoryRepo(bool resolveReturns = true, int applyReturnsRows = 1)
        {
            _resolveReturns = resolveReturns;
            _applyReturnsRows = applyReturnsRows;
        }
        public void Add(SyncConflict c) => _items[c.Id] = c;
        public Task<SyncConflict?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(id, out var v) ? v : null);
        public Task<IReadOnlyList<SyncConflict>> ListOpenAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SyncConflict>>(new List<SyncConflict>(_items.Values));
        public Task<int> OpenCountAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_items.Count);
        public Task<bool> ResolveAsync(Guid id, ConflictResolution r, Guid by, DateTimeOffset at, string note, CancellationToken ct = default) =>
            Task.FromResult(_resolveReturns);
        public Task<int> ApplyLocalVersionAsync(string t, string r, IReadOnlyDictionary<string, object?> v, CancellationToken ct = default) =>
            Task.FromResult(_applyReturnsRows);
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _g;
        private FakePerms(HashSet<Permission> g) => _g = g;
        public static FakePerms None() => new(new());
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
