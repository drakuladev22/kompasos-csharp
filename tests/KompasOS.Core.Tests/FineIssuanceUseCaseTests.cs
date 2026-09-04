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
/// SPEC bölmə 4 — <see cref="FineIssuanceUseCase"/> — YENİ cərimə yaradılışı.
/// Bu testlər YENİ Domain aqreqatının UseCase-də FAKTIKI istifadəsini yoxlayır:
/// idempotentlik, hadisə dispatchi, dörd-şərtli aqreqat qadağalarının UseCase səviyyəsindən buraxılışı.
/// </summary>
public class FineIssuanceUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Op = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid FineType = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Leave = new("66666666-6666-6666-6666-666666666666");
    private static readonly Guid IdemA = new("77777777-7777-7777-7777-777777777777");
    private static readonly Guid IdemB = new("88888888-8888-8888-8888-888888888888");

    // ─────────────────────────── AUTO_DELAY ─────────────────────────── //

    [Fact]
    public async Task IssueAutoDelay_Creates_Persists_And_Dispatches_Event()
    {
        var repo = new InMemoryFineRepo();
        var events = new CapturingDispatcher();
        var uc = new FineIssuanceUseCase(repo, events, new FakeClock(), new NoopAudit(), AlwaysAllowPermissions.Instance);

        var fine = await uc.IssueAutoDelayAsync(
            Tenant, Emp, Store, Leave, new Money(15m), IdemA);

        Assert.Equal(FineStatus.PendingReview, fine.Status);
        Assert.Equal(new Money(15m), fine.Amount);
        Assert.Same(fine, repo.Saved[fine.Id]);
        Assert.Single(events.All, e => e is FineIssuedEvent);
    }

    [Fact]
    public async Task IssueAutoDelay_Same_IdempotencyKey_Returns_Existing_Not_New()
    {
        // D7 audit tapıntısı: ikiqat GUI klikinin nəticəsi tək cərimə olmalıdır.
        var repo = new InMemoryFineRepo();
        var events = new CapturingDispatcher();
        var uc = new FineIssuanceUseCase(repo, events, new FakeClock(), new NoopAudit(), AlwaysAllowPermissions.Instance);

        var first = await uc.IssueAutoDelayAsync(Tenant, Emp, Store, Leave, new Money(15m), IdemA);
        var second = await uc.IssueAutoDelayAsync(Tenant, Emp, Store, Leave, new Money(15m), IdemA);

        Assert.Same(first, second);
        Assert.Single(repo.Saved);
        // İkinci çağırışda YENİ hadisə yayılmır — cəriməs yaradılmadı.
        Assert.Single(events.All, e => e is FineIssuedEvent);
    }

    [Fact]
    public async Task IssueAutoDelay_Distinct_IdempotencyKeys_Yield_Two_Fines()
    {
        var repo = new InMemoryFineRepo();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(), new FakeClock(), new NoopAudit(), AlwaysAllowPermissions.Instance);

        var a = await uc.IssueAutoDelayAsync(Tenant, Emp, Store, Leave, new Money(15m), IdemA);
        var b = await uc.IssueAutoDelayAsync(Tenant, Emp, Store, Leave, new Money(20m), IdemB);

        Assert.NotSame(a, b);
        Assert.Equal(2, repo.Saved.Count);
    }

    // ─────────────────────────── MANUAL_CAMERA ─────────────────────────── //

    [Fact]
    public async Task IssueManual_Creates_Full_Fine_With_Evidence_And_Operator()
    {
        var repo = new InMemoryFineRepo();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(), new FakeClock(), new NoopAudit(), AlwaysAllowPermissions.Instance);

        var fine = await uc.IssueManualAsync(
            Tenant, Emp, Store, Op, FineType, new Money(50m),
            photoEvidenceUrl: "https://evidence/x.jpg",
            idempotencyKey: IdemA);

        Assert.Equal(FineSource.ManualCamera, fine.Source);
        Assert.Equal(Op, fine.IssuedBy);
        Assert.Equal(FineType, fine.FineTypeId);
        Assert.Equal("https://evidence/x.jpg", fine.PhotoEvidenceUrl);
    }

    [Fact]
    public async Task IssueManual_Empty_Photo_Bubbles_DomainRuleException()
    {
        // Aqreqat qadağası UseCase səviyyəsindən buraxılır (bir yerdən susdurulmur).
        var uc = new FineIssuanceUseCase(new InMemoryFineRepo(), new CapturingDispatcher(),
            new FakeClock(), new NoopAudit(), AlwaysAllowPermissions.Instance);
        await Assert.ThrowsAsync<DomainRuleException>(() => uc.IssueManualAsync(
            Tenant, Emp, Store, Op, FineType, new Money(50m),
            photoEvidenceUrl: "",
            idempotencyKey: IdemA));
    }

    [Fact]
    public async Task IssuedAt_Is_Taken_From_ServerClock_Not_LocalNow()
    {
        // TIME-1: IServerClock deterministik test üçün — DateTime.Now UseCase-də QADAĞANDIR.
        var fixedNow = new DateTimeOffset(2026, 3, 15, 8, 30, 0, TimeSpan.Zero);
        var clock = new FakeClock(fixedNow);
        var uc = new FineIssuanceUseCase(new InMemoryFineRepo(), new CapturingDispatcher(),
            clock, new NoopAudit(), AlwaysAllowPermissions.Instance);

        var fine = await uc.IssueAutoDelayAsync(Tenant, Emp, Store, Leave, new Money(15m), IdemA);
        Assert.Equal(fixedNow, fine.IssuedAt);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private sealed class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        private readonly ConcurrentDictionary<(Guid Tenant, Guid Key), Fine> _byIdem = new();

        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(fineId, out var f) ? f : null);

        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult(_byIdem.TryGetValue((tenantId, idempotencyKey), out var f) ? f : null);

        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());

        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Saved[fine.Id] = fine;
            if (fine.IdempotencyKey is Guid key)
                _byIdem[(fine.TenantId, key)] = fine;
            return Task.CompletedTask;
        }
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
        public FakeClock(DateTimeOffset? now = null) => _now = now ?? new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
