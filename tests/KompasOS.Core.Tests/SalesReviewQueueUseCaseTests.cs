#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class SalesReviewQueueUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid EmpOld = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid EmpNew = new("55555555-5555-5555-5555-555555555555");

    [Fact]
    public async Task Confirm_Throws_When_Suggested_Employee_Null()
    {
        var repo = new InMemoryRepo();
        var uc = MakeUc(repo, canManage: true);
        repo.Add(MakeItem(EmpOld: null, MatchConfidence.Unassigned));

        // Domain qadağa — təyin olunmamış sətir təsdiqlənə bilməz.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ConfirmAsync(Tenant, Actor, Tx));
    }

    [Fact]
    public async Task Confirm_On_LowConfidence_Passes_Through_And_Does_Not_Transfer_Points()
    {
        var repo = new InMemoryRepo();
        var points = new SpyPoints();
        var uc = MakeUc(repo, canManage: true, points: points);
        repo.Add(MakeItem(EmpOld, MatchConfidence.LowConfidenceMatch));

        var res = await uc.ConfirmAsync(Tenant, Actor, Tx);
        Assert.Equal(EmpOld, res.AssignedTo);
        Assert.False(res.PointsTransferred);
        Assert.False(points.Called);
    }

    [Fact]
    public async Task Reassign_Rejects_Short_Reason()
    {
        var repo = new InMemoryRepo();
        var uc = MakeUc(repo, canManage: true);
        repo.Add(MakeItem(EmpOld, MatchConfidence.LowConfidenceMatch));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            uc.ReassignAsync(Tenant, Actor, Tx, EmpNew, "Yeni İşçi", "iki"));
    }

    [Fact]
    public async Task Reassign_Transfers_Points_When_Employee_Changed()
    {
        var repo = new InMemoryRepo();
        var points = new SpyPoints();
        var uc = MakeUc(repo, canManage: true, points: points);
        repo.Add(MakeItem(EmpOld, MatchConfidence.LowConfidenceMatch));

        var res = await uc.ReassignAsync(Tenant, Actor, Tx, EmpNew, "Yeni İşçi", "manual düzəliş");
        Assert.Equal(EmpNew, res.AssignedTo);
        Assert.True(res.PointsTransferred);
        Assert.True(points.Called);
        Assert.Equal(EmpOld, points.From);
        Assert.Equal(EmpNew, points.To);
    }

    [Fact]
    public async Task Reassign_Blocked_Without_Permission()
    {
        var uc = MakeUc(new InMemoryRepo(), canManage: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.ReassignAsync(Tenant, Actor, Tx, EmpNew, "Yeni İşçi", "manual düzəliş"));
    }

    private static readonly Guid Tx = new("99999999-9999-9999-9999-999999999999");

    private static SalesReviewItem MakeItem(Guid? EmpOld, MatchConfidence conf) =>
        new(
            TransactionId: Tx,
            ServerName: "srv-1",
            OneCSellerId: "S1",
            OneCSellerName: "Əli",
            OneCStoreCode: "S001",
            OneCDocumentId: "D001",
            GrossAmount: new Money(100m),
            TransactionDate: new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero),
            Confidence: conf,
            MatchReason: null,
            SuggestedEmployeeId: EmpOld,
            SuggestedEmployeeName: EmpOld is null ? "" : "Əli",
            StoreId: Store);

    private static SalesReviewQueueUseCase MakeUc(
        ISalesReviewQueueRepository repo, bool canManage, ISalesPointsAdjuster? points = null)
    {
        var perms = canManage ? FakePerms.WithFlag(Permission.CanManageSalesPoints) : FakePerms.None();
        return new SalesReviewQueueUseCase(repo, points, perms, new FakeClock(), new NoopAudit());
    }

    private sealed class InMemoryRepo : ISalesReviewQueueRepository
    {
        private readonly ConcurrentDictionary<Guid, SalesReviewItem> _items = new();
        public void Add(SalesReviewItem item) => _items[item.TransactionId] = item;

        public Task<SalesReviewItem?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(id, out var v) ? v : null);
        public Task<IReadOnlyList<SalesReviewItem>> ListQueueAsync(Guid t, Guid? s, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SalesReviewItem>>(new List<SalesReviewItem>(_items.Values));
        public Task<int> QueueSizeAsync(Guid t, CancellationToken ct = default) => Task.FromResult(_items.Count);
        public Task AssignAsync(Guid id, Guid emp, Guid? s, Guid by, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task ConfirmAsync(Guid id, Guid by, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SpyPoints : ISalesPointsAdjuster
    {
        public bool Called { get; private set; }
        public Guid? From { get; private set; }
        public Guid? To { get; private set; }
        public Task TransferForTransactionAsync(Guid tenantId, Guid txId, Guid? fromEmp, Guid toEmp,
            Guid store, decimal gross, Guid actor, string reason, CancellationToken ct = default)
        {
            Called = true; From = fromEmp; To = toEmp;
            return Task.CompletedTask;
        }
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
            Task.FromResult((new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
