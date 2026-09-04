#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 4/6 — <see cref="FineReviewUseCase"/>: icmalda təsdiq/rədd, can_publish_fines
/// icazə qapısı, tenant-çarpaz sızmanın qarşısı.
/// </summary>
public class FineReviewUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherTenant = new("99999999-9999-9999-9999-999999999999");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Leave = new("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Reviewer = new("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Idem = new("88888888-8888-8888-8888-888888888888");

    [Fact]
    public async Task Approve_Without_Permission_Throws_And_Does_Not_Publish()
    {
        var repo = MakeRepoWithPendingFine(out var fine);
        var uc = MakeUc(repo, permissions: new FakePermissions(allowed: false));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.ApproveAsync(Tenant, Reviewer, fine.Id));
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task Approve_With_Permission_Publishes_Fine()
    {
        var repo = MakeRepoWithPendingFine(out var fine);
        var dispatcher = new CapturingDispatcher();
        var uc = MakeUc(repo, dispatcher: dispatcher);

        var result = await uc.ApproveAsync(Tenant, Reviewer, fine.Id);

        Assert.Equal(FineStatus.Published, result.Status);
        Assert.Equal(Reviewer, result.ReviewedBy);
        Assert.NotNull(result.AppealWindowClosesAt);
    }

    [Fact]
    public async Task Reject_With_Permission_Discards_Fine()
    {
        var repo = MakeRepoWithPendingFine(out var fine);
        var uc = MakeUc(repo);

        var result = await uc.RejectAsync(Tenant, Reviewer, fine.Id, "kifayət qədər uzun səbəb");

        Assert.Equal(FineStatus.Reversed, result.Status);
        Assert.Equal(Money.Zero, result.Amount);
    }

    [Fact]
    public async Task Reject_Without_Permission_Throws()
    {
        var repo = MakeRepoWithPendingFine(out var fine);
        var uc = MakeUc(repo, permissions: new FakePermissions(allowed: false));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.RejectAsync(Tenant, Reviewer, fine.Id, "kifayət qədər uzun səbəb"));
    }

    [Fact]
    public async Task Approve_Cross_Tenant_Fine_Throws_NotFound()
    {
        var repo = MakeRepoWithPendingFine(out var fine);
        var uc = MakeUc(repo);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(OtherTenant, Reviewer, fine.Id));
    }

    [Fact]
    public async Task Approve_Unknown_Fine_Throws_NotFound()
    {
        var uc = MakeUc(new InMemoryFineRepo());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Tenant, Reviewer, Guid.NewGuid()));
    }

    [Fact]
    public async Task Approve_With_Untrusted_Clock_Throws_Without_Mutating()
    {
        var repo = MakeRepoWithPendingFine(out var fine);
        var uc = MakeUc(repo, clock: new FakeClock(trust: TimeTrustLevel.Untrusted));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Tenant, Reviewer, fine.Id));
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static InMemoryFineRepo MakeRepoWithPendingFine(out Fine fine)
    {
        fine = Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.AutoDelay,
            new Money(15m), new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            leaveRequestId: Leave, idempotencyKey: Idem);
        fine.CollectEvents();
        var repo = new InMemoryFineRepo();
        repo.Saved[fine.Id] = fine;
        return repo;
    }

    private static FineReviewUseCase MakeUc(
        InMemoryFineRepo repo, FakePermissions? permissions = null,
        FakeClock? clock = null, CapturingDispatcher? dispatcher = null,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null,
        IFineEvidenceSyncReader? evidenceSync = null,
        IFineReviewEmployeeStatusReader? employees = null)
    {
        return new FineReviewUseCase(
            repo, permissions ?? new FakePermissions(allowed: true),
            clock ?? new FakeClock(), dispatcher ?? new CapturingDispatcher(), new NoopAudit(),
            limits ?? new TunableSystemLimits(), evidenceSync, employees);
    }

    private sealed class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();

        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(fineId, out var f) ? f : null);

        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);

        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());

        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Saved[fine.Id] = fine;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePermissions : IPermissionService
    {
        private readonly bool _allowed;
        public FakePermissions(bool allowed) => _allowed = allowed;

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(_allowed);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class CapturingDispatcher : IDomainEventDispatcher
    {
        public List<IDomainEvent> All { get; } = new();
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
        {
            All.AddRange(events);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public FakeClock(DateTimeOffset? now = null, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        {
            _now = now ?? new DateTimeOffset(2026, 3, 5, 10, 0, 0, TimeSpan.Zero);
            _trust = trust;
        }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, _trust));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
