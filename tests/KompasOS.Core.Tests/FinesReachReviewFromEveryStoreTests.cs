using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

#pragma warning disable CS0618 // TenantScope.ForTests / köhnə tək-filial port imzası — test köməkçiləridir

/// <summary>
/// Kameranın yazdığı cərimə İCMALA ÇATMALI və nəşr oluna bilməlidir (canlı QA, 2026-09-26).
///
/// <para>
/// <b>Qüsur:</b> «Cərimə İcmalı» və «Aylıq İcmal» gözləyən cərimələri <c>Guid.Empty</c>
/// filialı üçün soruşurdu — filial seçimi heç vaxt qurulmamışdı. Kamera iki cərimə yazdı,
/// icmal isə «gözləyən cərimə yoxdur» dedi: cərimə nəşr oluna, işçi onu görə, etiraz edə
/// bilmirdi. İndi icmal aktorun BÜTÜN filial sahəsini əhatə edir və «Bütün Filiallara
/// Göndər» hamısını bir batch-lə nəşr edir.
/// </para>
/// </summary>
public class FinesReachReviewFromEveryStoreTests
{
    private static readonly Guid TenantId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Enza = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Genclik = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Hr = new("33333333-0000-0000-0000-000000000003");

    [Fact]
    public async Task Publishing_all_covers_every_store_in_one_batch()
    {
        var repo = new ScopedRepo();
        var a = repo.Seed(Pending(Enza));
        var b = repo.Seed(Pending(Genclik));
        var uc = MakeUc(repo);

        var result = await uc.PublishAllInScopeAsync(
            StoreScope.AllStores(TenantScope.ForTests(TenantId)), TenantId, Hr);

        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x), result.AppliedFineIds.OrderBy(x => x));
        Assert.All(repo.Saved.Values, f => Assert.Equal(FineStatus.Published, f.Status));
        Assert.All(repo.Saved.Values, f => Assert.True(f.IsVisibleToEmployee));
    }

    [Fact]
    public async Task A_store_cluster_publishes_only_its_own_stores()
    {
        var repo = new ScopedRepo();
        var mine = repo.Seed(Pending(Enza));
        var foreign = repo.Seed(Pending(Genclik));
        var uc = MakeUc(repo);

        var result = await uc.PublishAllInScopeAsync(
            StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { Enza }), TenantId, Hr);

        Assert.Equal(new[] { mine.Id }, result.AppliedFineIds);
        Assert.Equal(FineStatus.PendingReview, repo.Saved[foreign.Id].Status);
    }

    /// <summary>
    /// Adapter səhv edib yad filialın cəriməsini qaytarsa, HEÇ NƏ nəşr olunmur — öz
    /// filialınınkı da. Yarım-nəşr «icmal bir qərardır» zəmanətini pozardı.
    /// </summary>
    [Fact]
    public async Task A_foreign_fine_from_the_adapter_stops_the_whole_batch_before_publishing()
    {
        var repo = new ScopedRepo { IgnoreScope = true };
        var mine = repo.Seed(Pending(Enza));
        var foreign = repo.Seed(Pending(Genclik));
        var uc = MakeUc(repo);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() => uc.PublishAllInScopeAsync(
            StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { Enza }), TenantId, Hr));

        Assert.Equal(FineStatus.PendingReview, repo.Saved[mine.Id].Status);
        Assert.Equal(FineStatus.PendingReview, repo.Saved[foreign.Id].Status);
    }

    /// <summary>
    /// Portun defolt implementasiyası: sayılı filiallar üçün hər filial soruşulur;
    /// «bütün filiallar» üçün isə AÇIQ istisna — boş siyahı qaytarmaq bu qüsurun özü idi.
    /// </summary>
    [Fact]
    public async Task The_default_port_asks_each_listed_store_and_refuses_all_stores_loudly()
    {
        IFineRepository repo = new PerStoreOnlyRepo(Pending(Enza), Pending(Genclik));

        var cluster = await repo.ListPendingReviewInScopeAsync(
            StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { Enza, Genclik }));
        Assert.Equal(2, cluster.Count);

        await Assert.ThrowsAsync<NotSupportedException>(() => repo.ListPendingReviewInScopeAsync(
            StoreScope.AllStores(TenantScope.ForTests(TenantId))));
    }

    // ─── köməkçilər ───

    private static Fine Pending(Guid store) =>
        Fine.Issue(
            fineId: Guid.NewGuid(), tenantId: TenantId, employeeId: Guid.NewGuid(), storeId: store,
            source: FineSource.ManualCamera, amount: new Money(20m),
            issuedAt: new DateTimeOffset(2026, 9, 26, 9, 0, 0, TimeSpan.Zero),
            fineTypeId: Guid.NewGuid(), issuedBy: Guid.NewGuid(),
            photoEvidenceUrl: "https://x/y.jpg", idempotencyKey: Guid.NewGuid());

    private static FineManagementUseCase MakeUc(IFineRepository repo) =>
        new(repo, new StubQueries(), new AllowingPermissions(),
            new FakeClock(), new NoopDispatcher(), new NoopAudit(),
            new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits());

    /// <summary>Scope-u həqiqətən tətbiq edən saxta adapter (Supabase/InMemory ilə eyni semantika).</summary>
    private sealed class ScopedRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        public bool IgnoreScope { get; init; }

        public Fine Seed(Fine f) { Saved[f.Id] = f; return f; }

        public Task<IReadOnlyList<Fine>> ListPendingReviewInScopeAsync(StoreScope scope, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Saved.Values
                .Where(f => f.Status == FineStatus.PendingReview)
                .Where(f => IgnoreScope || scope.Category == StoreScopeCategory.AllStores || scope.StoreIds.Contains(f.StoreId))
                .OrderBy(f => f.StoreId == Enza ? 0 : 1)
                .ToList());

        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(id, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Saved.Values.Where(f => f.StoreId == s).ToList());
        public Task SaveAsync(Fine f, CancellationToken ct = default) { Saved[f.Id] = f; return Task.CompletedTask; }
    }

    /// <summary>Yalnız köhnə tək-filial metodunu bilən adapter — defolt yolu sınayır.</summary>
    private sealed class PerStoreOnlyRepo : IFineRepository
    {
        private readonly List<Fine> _all;
        public PerStoreOnlyRepo(params Fine[] fines) => _all = fines.ToList();

        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(_all.Where(f => f.StoreId == s).ToList());
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_all.FirstOrDefault(f => f.Id == id));
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);
        public Task SaveAsync(Fine f, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubQueries : IFineBatchQueries
    {
        public Task<int> UndecidedAppealCountAsync(Guid t, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class AllowingPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 9, 26, 10, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
