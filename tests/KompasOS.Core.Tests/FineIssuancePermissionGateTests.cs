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
/// FAZA 6 / Y-31 — manual cərimə yolunda RUNTIME icazə qapısı.
/// <para>
/// <b>Nə sınmışdı:</b> <c>IssueManualAsync</c> yalnız <c>StoreScope.Assert</c> (mağaza
/// sərhədi) və saat etibarlılığını yoxlayırdı. <c>can_issue_fines</c> DAŞIMAYAN aktor —
/// məsələn fərdi DENY override-ı almış Camera Operator, ya da səhvən bu axına çıxarılmış
/// başqa rol — manual cərimə yaza bilirdi. Cərimə yazma səlahiyyətinin domen kodunda
/// zorlanması CLAUDE.md-nin qırmızı xəttidir; kataloq isə yalnız DEFOLTU təsvir edir,
/// effektiv icazəni fərdi override-lar dəyişir.
/// </para>
/// <para>
/// <b>Niyə avtomatik yol bu qapıdan keçmir:</b> <c>IssueAutoDelayAsync</c>-i operator deyil,
/// 3-STEP icazə axını (sistem) başladır — orada aktor məzuniyyəti təsdiqləyəndir, cərimə
/// verən deyil. Qapını hər iki yola tətbiq etsək, icazə axını cərimə yaza bilməzdi; aşağıda
/// bunun ayrıca testi var.
/// </para>
/// </summary>
public class FineIssuancePermissionGateTests
{
    private static readonly Guid TenantId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Store = new("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid Operator = new("dddddddd-0000-0000-0000-000000000004");
    private static readonly Guid FineType = new("eeeeeeee-0000-0000-0000-000000000005");
    private static readonly Guid Leave = new("ffffffff-0000-0000-0000-000000000006");

    private static StoreScope Scope() =>
        StoreScope.SingleStore(TenantScope.Create(TenantId), Store);

    // Manual cərimənin məbləği KATALOQDAN gəlir (anti-fraud) — 10 AZN aşağıdakı
    // `IssueManual`-ın göndərdiyi dəyərlə eyni olmalıdır, əks halda use case rədd edir.
    private static FineIssuanceUseCase Make(IPermissionService perms, RecordingAudit audit, InMemoryFineRepo repo) =>
        new(repo, new NoopDispatcher(), new FakeClock(), audit, perms,
            new StubFineTypeCatalog().With(FineType, TenantId, 10m), FixedRoles.OperatorOver(Operator));

    private static Task<Fine> IssueManual(FineIssuanceUseCase uc) =>
        uc.IssueManualAsync(
            Scope(), TenantId, Emp, Store, Operator, FineType,
            new Money(10m), "https://drive/evidence.jpg", Guid.NewGuid());

    [Fact]
    public async Task Operator_With_Permission_Can_Issue()
    {
        var repo = new InMemoryFineRepo();
        var uc = Make(TestPermissions.Only(Permission.CanIssueFines), new RecordingAudit(), repo);

        var fine = await IssueManual(uc);

        Assert.Equal(Emp, fine.EmployeeId);
        Assert.Single(repo.Saved);
    }

    [Fact]
    public async Task Operator_Without_Permission_Is_Rejected_And_No_Fine_Saved()
    {
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = Make(TestPermissions.DenyAll(), audit, repo);

        await Assert.ThrowsAsync<UnauthorizedFineIssuanceException>(() => IssueManual(uc));

        Assert.Empty(repo.Saved);
        Assert.Contains(audit.Actions, a => a.Contains("fine.issue.manual.denied", StringComparison.Ordinal));
    }

    /// <summary>
    /// Fail-closed: icazə mənbəyi çökəndə «icazə var» fərz edilmir. Python versiyasında
    /// təkrarlanan fail-open sinfinin qarşısını alır.
    /// </summary>
    [Fact]
    public async Task Permission_Service_Failure_Blocks_Issuance()
    {
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = Make(new ThrowingPermissions(), audit, repo);

        await Assert.ThrowsAsync<UnauthorizedFineIssuanceException>(() => IssueManual(uc));

        Assert.Empty(repo.Saved);
        Assert.Contains(audit.Actions, a => a.Contains("fine.issue.manual.permission_unavailable", StringComparison.Ordinal));
    }

    // ─── Self + Strict Hierarchy (canlı QA, 2026-09-26) ───
    //
    // Kamera nəzarətçisi ÖZÜNƏ cərimə yaza bilmişdi, siyahısında HR və digər nəzarətçilər
    // də var idi. Qayda UI-da süzülür, lakin qapı DOMENDƏDİR — ikisi də lazımdır.

    private static FineIssuanceUseCase MakeWithRoles(RecordingAudit audit, InMemoryFineRepo repo, IPosThresholdRoleLookup? roles) =>
        new(repo, new NoopDispatcher(), new FakeClock(), audit, TestPermissions.Only(Permission.CanIssueFines),
            new StubFineTypeCatalog().With(FineType, TenantId, 10m), roles);

    private static Task<Fine> IssueManualTo(FineIssuanceUseCase uc, Guid target) =>
        uc.IssueManualAsync(
            Scope(), TenantId, target, Store, Operator, FineType,
            new Money(10m), "https://drive/evidence.jpg", Guid.NewGuid());

    [Fact]
    public async Task Operator_Cannot_Fine_Themself()
    {
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = MakeWithRoles(audit, repo, FixedRoles.OperatorOver(Operator));

        await Assert.ThrowsAsync<UnauthorizedFineIssuanceException>(() => IssueManualTo(uc, Operator));

        Assert.Empty(repo.Saved);
        Assert.Contains(audit.Actions, a => a.Contains("fine.issue.manual.self_denied", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(SystemRole.CameraOperator)]   // eyni pillə — qarşılıqlı təzyiq aləti olmasın
    [InlineData(SystemRole.HrAdmin)]          // eyni pillə — HR öz etiraz qərarına tərəf olmasın
    [InlineData(SystemRole.Ceo)]              // yuxarı pillə
    public async Task Operator_Cannot_Fine_A_Peer_Or_A_Superior(SystemRole targetRole)
    {
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = MakeWithRoles(audit, repo, FixedRoles.OperatorOver(Operator).With(Emp, targetRole));

        await Assert.ThrowsAsync<UnauthorizedFineIssuanceException>(() => IssueManualTo(uc, Emp));

        Assert.Empty(repo.Saved);
        Assert.Contains(audit.Actions, a => a.Contains("fine.issue.manual.hierarchy_denied", StringComparison.Ordinal));
    }

    /// <summary>İşçinin rolu oxunmursa (tapılmadı) da rədd — «bilinmir» icazə demək deyil.</summary>
    [Fact]
    public async Task Unknown_Target_Role_Is_Refused()
    {
        var repo = new InMemoryFineRepo();
        var uc = MakeWithRoles(new RecordingAudit(), repo,
            new FixedRoles(defaultRole: null).With(Operator, SystemRole.CameraOperator));

        await Assert.ThrowsAsync<UnauthorizedFineIssuanceException>(() => IssueManualTo(uc, Emp));
        Assert.Empty(repo.Saved);
    }

    /// <summary>Rol portu unudulsa qapı AÇIQ qalmır — kataloq qapısı ilə eyni fail-closed qayda.</summary>
    [Fact]
    public async Task Missing_Role_Port_Fails_Closed()
    {
        var repo = new InMemoryFineRepo();
        var uc = MakeWithRoles(new RecordingAudit(), repo, roles: null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => IssueManualTo(uc, Emp));
        Assert.Empty(repo.Saved);
    }

    /// <summary>Avtomatik (3-STEP) gecikmə cəriməsi operator səlahiyyətindən ASILI DEYİL.</summary>
    [Fact]
    public async Task Auto_Delay_Fine_Does_Not_Require_Issue_Permission()
    {
        var repo = new InMemoryFineRepo();
        var uc = Make(TestPermissions.DenyAll(), new RecordingAudit(), repo);

        var fine = await uc.IssueAutoDelayAsync(
            Scope(), TenantId, Emp, Store, Leave, new Money(24m),
            FineIssuanceUseCase.AutoDelayIdempotencyKey(TenantId, Leave));

        Assert.Equal(FineSource.AutoDelay, fine.Source);
        Assert.Single(repo.Saved);
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    private sealed class ThrowingPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => throw new InvalidOperationException("icazə bazası əlçatmazdır");
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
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
            if (fine.IdempotencyKey is Guid key)
                _byIdem[(fine.TenantId, key)] = fine;
            return Task.CompletedTask;
        }
    }
}
