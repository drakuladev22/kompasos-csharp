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

// Batch D Wave 9 — FineIssuanceUseCase StoreScope integration. can_issue_fines onsuz da
// CameraOnly-dır (Store Manager daşıyammır), amma StoreScope defense-in-depth qatıdır:
// SEC-004 (structural role escalation) və ya tenant içində multi-store operator sızmasına qarşı.
#pragma warning disable CS0618

public class FineIssuanceStoreScopeTests
{
    private static readonly Guid TenantId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Emp = new("33333333-0000-0000-0000-000000000003");
    private static readonly Guid Leave = new("44444444-0000-0000-0000-000000000004");
    private static readonly Guid Op = new("55555555-0000-0000-0000-000000000005");
    private static readonly Guid FineType = new("66666666-0000-0000-0000-000000000006");
    private static readonly Guid IdemA = new("77777777-0000-0000-0000-000000000007");
    private static readonly Guid IdemB = new("88888888-0000-0000-0000-000000000008");

    // ─── AUTO_DELAY ───

    [Fact]
    public async Task StoreManager_öz_mağazasına_auto_delay_cəriməsi_yaza_bilir()
    {
        var (uc, repo) = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var fine = await uc.IssueAutoDelayAsync(
            scope, TenantId, Emp, ManagerStore, Leave, new Money(15m), IdemA);

        Assert.NotNull(fine);
        Assert.Equal(ManagerStore, fine.StoreId);
        Assert.Single(repo.Saved);
    }

    [Fact]
    public async Task StoreManager_başqa_mağazada_auto_delay_yaza_bilməz()
    {
        var (uc, repo) = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(TenantId), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.IssueAutoDelayAsync(scope, TenantId, Emp, OtherStore, Leave, new Money(15m), IdemA));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("fine.issue.auto_delay", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        // Fail-closed: repo-ya heç nə yazılmamalıdır.
        Assert.Empty(repo.Saved);
    }

    [Fact]
    public async Task HrAdmin_AllStores_hər_mağazada_auto_delay_yaza_bilir()
    {
        var (uc, repo) = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(TenantId));

        await uc.IssueAutoDelayAsync(scope, TenantId, Emp, ManagerStore, Leave, new Money(15m), IdemA);
        await uc.IssueAutoDelayAsync(scope, TenantId, Emp, OtherStore, Leave, new Money(20m), IdemB);

        Assert.Equal(2, repo.Saved.Count);
    }

    // ─── MANUAL_CAMERA ───

    [Fact]
    public async Task SingleStore_operator_öz_kiosk_mağazasında_manual_cərimə_yaza_bilir()
    {
        var (uc, repo) = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(TenantId), ManagerStore);

        var fine = await uc.IssueManualAsync(
            scope, TenantId, Emp, ManagerStore, Op, FineType,
            new Money(50m), photoEvidenceUrl: "https://x/y.jpg", idempotencyKey: IdemA);

        Assert.Equal(FineSource.ManualCamera, fine.Source);
        Assert.Equal(ManagerStore, fine.StoreId);
    }

    [Fact]
    public async Task SingleStore_operator_başqa_mağazada_manual_cərimə_yaza_bilməz()
    {
        var (uc, _) = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(TenantId), ManagerStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.IssueManualAsync(scope, TenantId, Emp, OtherStore, Op, FineType,
                new Money(50m), photoEvidenceUrl: "https://x/y.jpg", idempotencyKey: IdemA));

        Assert.Equal("fine.issue.manual", ex.Operation);
    }

    // ─── köməkçilər ───

    private static (FineIssuanceUseCase Uc, InMemoryFineRepo Repo) MakeUc()
    {
        var repo = new InMemoryFineRepo();
        var uc = new FineIssuanceUseCase(repo, new NoopDispatcher(), new FakeClock(), new NoopAudit(), AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, TenantId, 50m), FixedRoles.OperatorOver(Op));
        return (uc, repo);
    }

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
            if (fine.IdempotencyKey is Guid key) _byIdem[(fine.TenantId, key)] = fine;
            return Task.CompletedTask;
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
