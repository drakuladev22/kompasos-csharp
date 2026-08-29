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

// Batch D — Wave 12 D5: SalesReviewQueueUseCase StoreScope integration.
// Store Manager başqa mağazanın satış-növbəsi sətrinə toxuna bilməz — anti-fraud
// xal-köçürməsi mağaza sərhədini keçməməlidir.
#pragma warning disable CS0618

public class SalesReviewStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d500");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d500");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d500");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d500");
    private static readonly Guid EmpOld = new("cccccccc-0000-0000-0000-00000000d500");
    private static readonly Guid EmpNew = new("dddddddd-0000-0000-0000-00000000d500");
    private static readonly Guid Tx = new("99999999-0000-0000-0000-00000000d500");

    [Fact]
    public async Task AllStores_HR_hər_mağazada_reassign_edir()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        repo.Add(MakeItem(EmpOld, ManagerStore));
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var res = await uc.ReassignAsync(scope, ManagerStore, Tenant, Actor, Tx, EmpNew, "Yeni İşçi", "manual düzəliş");

        Assert.Equal(EmpNew, res.AssignedTo);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_reassign_uğurla()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        repo.Add(MakeItem(EmpOld, ManagerStore));
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var res = await uc.ReassignAsync(scope, ManagerStore, Tenant, Actor, Tx, EmpNew, "Yeni İşçi", "manual düzəliş");

        Assert.Equal(EmpNew, res.AssignedTo);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_reassign_atılır()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        repo.Add(MakeItem(EmpOld, OtherStore));
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ReassignAsync(scope, OtherStore, Tenant, Actor, Tx, EmpNew, "Yeni İşçi", "manual düzəliş"));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("sales_queue.reassign", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_confirm_atılır()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        repo.Add(MakeItem(EmpOld, OtherStore, MatchConfidence.ManualMatch));
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ConfirmAsync(scope, OtherStore, Tenant, Actor, Tx));

        Assert.Equal("sales_queue.confirm", ex.Operation);
    }

    private static SalesReviewItem MakeItem(Guid? emp, Guid store, MatchConfidence conf = MatchConfidence.LowConfidenceMatch) =>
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
            SuggestedEmployeeId: emp,
            SuggestedEmployeeName: emp is null ? "" : "Əli",
            StoreId: store);

    private static SalesReviewQueueUseCase MakeUc(ISalesReviewQueueRepository repo) =>
        new(repo, points: null, new FakePerms(), new FakeClock(), new NoopAudit());

    private sealed class Repo : ISalesReviewQueueRepository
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

    private sealed class FakePerms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) => Task.FromResult(true);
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

#pragma warning restore CS0618
