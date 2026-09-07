#pragma warning disable CS0618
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

/// <summary>
/// SPEC bölmə 4/6 — <see cref="FineManagementUseCase"/>.
/// Kritik invariantlar:
/// (1) can_publish_fines səlahiyyəti tələb olunur;
/// (2) toplu nəşr eyni batch_id ilə auditə düşür;
/// (3) VƏZİFƏ AYRILIĞI — cəriməni yazan operator onu ləğv edə BİLMƏZ;
/// (4) etirazdan kənar Reverse yalnız nəşr olunmuş cəriməyə tətbiq edilir (domain qadağa).
/// </summary>
public class FineManagementUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Op = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Emp = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Store = new("55555555-5555-5555-5555-555555555555");

    [Fact]
    public async Task PublishBatch_Blocked_Without_Permission()
    {
        var uc = MakeUc(canPublish: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.PublishBatchAsync(Tenant, Actor, Store));
    }

    [Fact]
    public async Task PublishBatch_All_Applied_Fines_Share_Batch_Id()
    {
        var repo = new InMemoryRepo();
        repo.SeedPending(MakePendingAutoDelay(1));
        repo.SeedPending(MakePendingAutoDelay(2));
        var uc = MakeUc(canPublish: true, repo: repo);

        var result = await uc.PublishBatchAsync(Tenant, Actor, Store);
        Assert.Equal(2, result.AppliedFineIds.Count);
        foreach (var id in result.AppliedFineIds)
        {
            Assert.Equal(FineStatus.Published, repo.Saved[id].Status);
            Assert.Equal(result.BatchId, repo.Saved[id].ReviewBatchId);
        }
    }

    [Fact]
    public async Task DiscardBatch_Marks_Fines_Reversed_Not_Physically_Deleted()
    {
        var repo = new InMemoryRepo();
        var pending = MakePendingAutoDelay(1);
        repo.SeedPending(pending);
        var uc = MakeUc(canPublish: true, repo: repo);

        var result = await uc.DiscardBatchAsync(Tenant, Actor, new[] { pending.Id }, "yalnış hesablama idi");
        Assert.Single(result.AppliedFineIds);
        // Sətir SİLİNMİR — status REVERSED olur.
        Assert.Equal(FineStatus.Reversed, repo.Saved[pending.Id].Status);
    }

    [Fact]
    public async Task Reverse_Rejects_When_Actor_Is_Issuer()
    {
        var repo = new InMemoryRepo();
        var fine = MakePublishedManual(Op);
        repo.Saved[fine.Id] = fine;
        var uc = MakeUc(canPublish: true, repo: repo);

        // Op cəriməni yazan operatordur — özünü ləğv edə bilməz.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.ReverseAsync(Tenant, Op, fine.Id, "səhv verildi hesab edirəm"));
        Assert.Equal(FineStatus.Published, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task Reverse_By_Different_Actor_Sets_Reversed()
    {
        var repo = new InMemoryRepo();
        var fine = MakePublishedManual(Op);
        repo.Saved[fine.Id] = fine;
        var uc = MakeUc(canPublish: true, repo: repo);

        var reversed = await uc.ReverseAsync(Tenant, Actor, fine.Id, "səhv verildi hesab edirəm");
        Assert.Equal(FineStatus.Reversed, reversed.Status);
    }

    [Fact]
    public async Task Reverse_On_Pending_Throws_Domain_Rule()
    {
        // Domain: yalnız nəşr olunmuş cərimə Reverse edilə bilər.
        var repo = new InMemoryRepo();
        var pending = MakePendingAutoDelay(1);
        repo.Saved[pending.Id] = pending;
        var uc = MakeUc(canPublish: true, repo: repo);

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            uc.ReverseAsync(Tenant, Actor, pending.Id, "səhv verildi hesab edirəm"));
    }

    private static Fine MakePendingAutoDelay(int seed) =>
        Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: Tenant,
            employeeId: Emp,
            storeId: Store,
            source: FineSource.AutoDelay,
            amount: new Money(10m * seed),
            issuedAt: new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            leaveRequestId: Guid.NewGuid(),
            idempotencyKey: Guid.NewGuid());

    private static Fine MakePublishedManual(Guid issuer)
    {
        var f = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: Tenant,
            employeeId: Emp,
            storeId: Store,
            source: FineSource.ManualCamera,
            amount: new Money(50m),
            issuedAt: new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            fineTypeId: Guid.NewGuid(),
            issuedBy: issuer,
            photoEvidenceUrl: "https://x/y.jpg",
            idempotencyKey: Guid.NewGuid());
        f.Publish(reviewedBy: Guid.NewGuid(), publishedAt: new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero));
        f.CollectEvents();
        return f;
    }

    /// <summary>
    /// TAPINTI #2 — toplu nəşr <c>FINE_APPEAL_WINDOW_HOURS</c> parametrini oxuyur.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>PublishBatchAsync</c> limiti HEÇ VAXT oxumurdu. Ekran
    /// parametri ötürmür, <c>Fine.Publish</c> isə <c>null</c> gələndə obyektin öz dəyərini
    /// saxlayır, o dəyər isə <c>Fine.Reconstitute</c>-un qoyduğu sabit 72-dir. Nəticədə
    /// <c>FINE_APPEAL_WINDOW_HOURS = 120</c> təyin etmiş tenant-ın işçisi 48 saatını
    /// SÜKUTLA itirirdi. Tək sətir yolu (<c>FineReviewUseCase</c>) onsuz da düzgün idi —
    /// yəni eyni cərimə hansı ekrandan nəşr olunduğuna görə fərqli hüquq alırdı.
    /// </para>
    /// </summary>
    [Fact]
    public async Task PublishBatch_Uses_The_Tenant_Appeal_Window_Not_The_Hardcoded_72h()
    {
        var repo = new InMemoryRepo();
        repo.SeedPending(MakePendingAutoDelay(1));

        var uc = new FineManagementUseCase(
            repo, new StubQueries(), FakePerms.WithFlag(Permission.CanPublishFines),
            new FakeClock(), new NoopDispatcher(), new NoopAudit(),
            new TestAnnualLeave.OverrideLimits(
                (KompasOS.Core.Domain.Policies.SystemLimitKey.FineAppealWindowHours, "120")));

        var result = await uc.PublishBatchAsync(
            StoreScope.AllStores(TenantScope.Create(Tenant)), Tenant, Guid.NewGuid(), Store);

        var published = repo.Saved[Assert.Single(result.AppliedFineIds)];
        Assert.Equal(120, published.AppealWindowHours);
    }

    /// <summary>Qüsurlu (≤0) limit SPEC defoltuna düşür — etiraz hüququ sıfırlanmır.</summary>
    [Fact]
    public async Task A_zero_appeal_window_limit_falls_back_to_the_spec_default()
    {
        var repo = new InMemoryRepo();
        repo.SeedPending(MakePendingAutoDelay(1));

        var uc = new FineManagementUseCase(
            repo, new StubQueries(), FakePerms.WithFlag(Permission.CanPublishFines),
            new FakeClock(), new NoopDispatcher(), new NoopAudit(),
            new TestAnnualLeave.OverrideLimits(
                (KompasOS.Core.Domain.Policies.SystemLimitKey.FineAppealWindowHours, "0")));

        var result = await uc.PublishBatchAsync(
            StoreScope.AllStores(TenantScope.Create(Tenant)), Tenant, Guid.NewGuid(), Store);

        var published = repo.Saved[Assert.Single(result.AppliedFineIds)];
        Assert.Equal(Fine.DefaultAppealWindowHours, published.AppealWindowHours);
    }


    private static FineManagementUseCase MakeUc(bool canPublish, InMemoryRepo? repo = null)
    {
        var perms = canPublish ? FakePerms.WithFlag(Permission.CanPublishFines) : FakePerms.None();
        return new FineManagementUseCase(
            repo ?? new InMemoryRepo(),
            new StubQueries(),
            perms,
            new FakeClock(),
            new NoopDispatcher(),
            new NoopAudit(), new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits());
    }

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
