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

// Batch D Wave 9 — FineReviewUseCase StoreScope integration. can_publish_fines Store Manager-də
// yoxdur (CameraOnly), amma StoreScope defense-in-depth: HR_Admin/Root çoxlu mağazaya sahibdirsə,
// UI-də səhvən başqa mağazanın fine-ı açıldıqda fail-closed atır (audit sızma qapısı).
#pragma warning disable CS0618

public class FineReviewStoreScopeTests
{
    private static readonly Guid TenantId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Emp = new("33333333-0000-0000-0000-000000000003");
    private static readonly Guid Leave = new("44444444-0000-0000-0000-000000000004");
    private static readonly Guid Reviewer = new("55555555-0000-0000-0000-000000000005");

    [Fact]
    public async Task Approve_öz_mağaza_scope_ilə_publisher_uğurla_təsdiq_edir()
    {
        var repo = MakeRepoWithPendingFine(store: ManagerStore, out var fine);
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var result = await uc.ApproveAsync(scope, TenantId, Reviewer, fine.Id);

        Assert.Equal(FineStatus.Published, result.Status);
    }

    [Fact]
    public async Task Approve_başqa_mağaza_scope_StoreScopeViolationException_atır()
    {
        var repo = MakeRepoWithPendingFine(store: OtherStore, out var fine);
        var uc = MakeUc(repo);
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(scope, TenantId, Reviewer, fine.Id));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("fine.review.approve", ex.Operation);
        // Fail-closed: mutation baş verməyib.
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task Reject_başqa_mağaza_scope_StoreScopeViolationException_atır()
    {
        var repo = MakeRepoWithPendingFine(store: OtherStore, out var fine);
        var uc = MakeUc(repo);
        var scope = StoreScope.SingleStore(TenantScope.ForTests(TenantId), ManagerStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RejectAsync(scope, TenantId, Reviewer, fine.Id, "kifayət qədər uzun səbəb burada"));

        Assert.Equal("fine.review.reject", ex.Operation);
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task HrAdmin_AllStores_hər_hansı_mağazadakı_cəriməni_təsdiq_edə_bilir()
    {
        var repoA = MakeRepoWithPendingFine(store: ManagerStore, out var fineA);
        var repoB = MakeRepoWithPendingFine(store: OtherStore, out var fineB);
        var scope = StoreScope.AllStores(TenantScope.ForTests(TenantId));

        var resultA = await MakeUc(repoA).ApproveAsync(scope, TenantId, Reviewer, fineA.Id);
        var resultB = await MakeUc(repoB).ApproveAsync(scope, TenantId, Reviewer, fineB.Id);

        Assert.Equal(FineStatus.Published, resultA.Status);
        Assert.Equal(FineStatus.Published, resultB.Status);
    }

    // ─── köməkçilər ───

    private static InMemoryFineRepo MakeRepoWithPendingFine(Guid store, out Fine fine)
    {
        fine = Fine.Issue(
            Guid.NewGuid(), TenantId, Emp, store, FineSource.AutoDelay,
            new Money(15m), new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            leaveRequestId: Leave, idempotencyKey: Guid.NewGuid());
        fine.CollectEvents();
        var repo = new InMemoryFineRepo();
        repo.Saved[fine.Id] = fine;
        return repo;
    }

    private static FineReviewUseCase MakeUc(InMemoryFineRepo repo) =>
        new(repo, new AllowingPermissions(), new FakeClock(), new NoopDispatcher(), new NoopAudit(),
            new TunableSystemLimits());

    private sealed class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();

        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(fineId, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default) { Saved[fine.Id] = fine; return Task.CompletedTask; }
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
