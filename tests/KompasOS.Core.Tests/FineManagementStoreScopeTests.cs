using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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

// Batch D Wave 9 — FineManagementUseCase StoreScope integration. can_publish_fines Store Manager-də
// yoxdur, amma StoreScope batch mağaza sərhədini AYRICA qatlayır — HR_Admin çoxlu mağaza sahibidir,
// UI-də başqa mağaza fine ID-si səhvən batch-ə düşsə fail-fast atmalıdır.
#pragma warning disable CS0618

public class FineManagementStoreScopeTests
{
    private static readonly Guid TenantId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Actor = new("33333333-0000-0000-0000-000000000003");
    private static readonly Guid Op = new("44444444-0000-0000-0000-000000000004");
    private static readonly Guid Emp = new("55555555-0000-0000-0000-000000000005");

    // ─── PublishBatch ───

    [Fact]
    public async Task PublishBatch_öz_mağaza_scope_uğurla_keçir()
    {
        var repo = new InMemoryRepo();
        repo.SeedPending(MakePending(ManagerStore));
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var result = await uc.PublishBatchAsync(scope, TenantId, Actor, ManagerStore);

        Assert.Single(result.AppliedFineIds);
    }

    [Fact]
    public async Task PublishBatch_başqa_mağaza_scope_StoreScopeViolationException_atır()
    {
        var repo = new InMemoryRepo();
        repo.SeedPending(MakePending(OtherStore));
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.PublishBatchAsync(scope, TenantId, Actor, OtherStore));

        Assert.Equal("fine.publish_batch", ex.Operation);
        // Batch içindəki cərimə heç Publish edilməmişdir.
        foreach (var f in repo.Saved.Values)
            Assert.Equal(FineStatus.PendingReview, f.Status);
    }

    // ─── DiscardBatch (per-fine store yoxlaması) ───

    [Fact]
    public async Task DiscardBatch_bütün_fine_ler_öz_mağazadadırsa_uğurla_ləğv_edir()
    {
        var repo = new InMemoryRepo();
        var f1 = MakePending(ManagerStore);
        var f2 = MakePending(ManagerStore);
        repo.Saved[f1.Id] = f1; repo.Saved[f2.Id] = f2;
        var uc = MakeUc(repo);
        var scope = StoreScope.SingleStore(TenantScope.ForTests(TenantId), ManagerStore);

        var result = await uc.DiscardBatchAsync(scope, TenantId, Actor,
            new[] { f1.Id, f2.Id }, "toplu ləğv səbəbi 10 hərf+");

        Assert.Equal(2, result.AppliedFineIds.Count);
    }

    [Fact]
    public async Task DiscardBatch_batch_də_yad_mağaza_fine_i_olsa_fail_fast_atır()
    {
        var repo = new InMemoryRepo();
        var mine = MakePending(ManagerStore);
        var foreign = MakePending(OtherStore);
        repo.Saved[mine.Id] = mine; repo.Saved[foreign.Id] = foreign;
        var uc = MakeUc(repo);
        var scope = StoreScope.SingleStore(TenantScope.ForTests(TenantId), ManagerStore);

        // Sıra vacibdir: mine əvvəl Discard olur, sonra foreign çağırılanda throw — fail-fast
        // yarım-batch: mine artıq REVERSED, foreign PendingReview. Bu davranış qismən idxal
        // sızma qapısıdır (bax UC şərhi) — daha yaxşı davranış NOT-idxal-etmək, yəni batch
        // scope-un öncədən yoxlanması UI qatının işidir.
        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.DiscardBatchAsync(scope, TenantId, Actor,
                new[] { mine.Id, foreign.Id }, "toplu ləğv səbəbi 10 hərf+"));

        Assert.Equal(FineStatus.PendingReview, repo.Saved[foreign.Id].Status);
    }

    // ─── Reverse (fine-load-then-assert) ───

    [Fact]
    public async Task Reverse_başqa_mağazadakı_cəriməni_ləğv_edə_bilməz()
    {
        var repo = new InMemoryRepo();
        var published = MakePublishedManual(OtherStore, issuer: Op);
        repo.Saved[published.Id] = published;
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ReverseAsync(scope, TenantId, Actor, published.Id, "səhv verildi hesab edirəm"));

        Assert.Equal("fine.reverse", ex.Operation);
        // Ləğv baş verməyib.
        Assert.Equal(FineStatus.Published, repo.Saved[published.Id].Status);
    }

    [Fact]
    public async Task Reverse_HrAdmin_AllStores_hər_mağazada_uğurla_keçir()
    {
        var repo = new InMemoryRepo();
        var published = MakePublishedManual(OtherStore, issuer: Op);
        repo.Saved[published.Id] = published;
        var uc = MakeUc(repo);
        var scope = StoreScope.AllStores(TenantScope.ForTests(TenantId));

        var reversed = await uc.ReverseAsync(scope, TenantId, Actor, published.Id, "səhv verildi hesab edirəm");
        Assert.Equal(FineStatus.Reversed, reversed.Status);
    }

    // ─── köməkçilər ───

    private static Fine MakePending(Guid store) =>
        Fine.Issue(
            fineId: Guid.NewGuid(), tenantId: TenantId, employeeId: Emp, storeId: store,
            source: FineSource.AutoDelay, amount: new Money(20m),
            issuedAt: new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            leaveRequestId: Guid.NewGuid(), idempotencyKey: Guid.NewGuid());

    private static Fine MakePublishedManual(Guid store, Guid issuer)
    {
        var f = Fine.Issue(
            fineId: Guid.NewGuid(), tenantId: TenantId, employeeId: Emp, storeId: store,
            source: FineSource.ManualCamera, amount: new Money(50m),
            issuedAt: new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            fineTypeId: Guid.NewGuid(), issuedBy: issuer,
            photoEvidenceUrl: "https://x/y.jpg", idempotencyKey: Guid.NewGuid());
        f.Publish(reviewedBy: Guid.NewGuid(),
            publishedAt: new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero));
        f.CollectEvents();
        return f;
    }

    private static FineManagementUseCase MakeUc(InMemoryRepo repo) =>
        new(repo, new StubQueries(), new AllowingPermissions(),
            new FakeClock(), new NoopDispatcher(), new NoopAudit(),
            new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits());

    private sealed class InMemoryRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        private readonly List<Fine> _pending = new();

        public void SeedPending(Fine f) { _pending.Add(f); Saved[f.Id] = f; }

        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(id, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(_pending);
        public Task SaveAsync(Fine f, CancellationToken ct = default) { Saved[f.Id] = f; return Task.CompletedTask; }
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
            Task.FromResult((new DateTimeOffset(2026, 3, 5, 10, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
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
