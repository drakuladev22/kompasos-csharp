using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Camera;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using LeaveRequestAggregate = KompasOS.Core.Domain.Leaves.LeaveRequest;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-16 — CÜT NƏZARƏT OVERRIDE-I ƏBƏDİ GÖZLƏMƏDƏ QALIRDI.
///
/// <para>
/// <b>Qüsur:</b> <c>LeaveVerificationUseCase.ApproveOverrideAsync</c> və
/// <c>RejectOverrideAsync</c> bütün <c>src/</c> üzrə SIFIR çağıranlı idi. Operator 30
/// dəqiqədən böyük vaxt düzəlişi tətbiq edəndə <c>ManualOverride.IsEffective</c> düzgün
/// şəkildə <c>false</c> qalırdı, LAKİN onu təsdiqləyəcək və ya rədd edəcək EKRAN yox idi:
/// işçinin icazəsi bağlanmır, operator isə <c>RequireNoPendingOverride</c> səbəbindən
/// ikinci cəhd də edə bilmirdi — çıxışsız kilid.
/// </para>
///
/// <para>
/// <b>Testlərin ölçdüyü şey:</b> gözləyən düzəliş operatorun növbə ekranında GÖRÜNÜR,
/// təsdiq/rədd use case-ə HƏQİQƏTƏN gedir və nəticə domendə əks olunur. Ayrıca
/// «görmək = səlahiyyət» qapısı yoxlanılır: flag olmayan aktor üçün sətir ümumiyyətlə
/// doldurulmur.
/// </para>
/// </summary>
public class DualControlOverrideQueueTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Operator = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Approver = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private const string OverrideReason = "Kamera qeydi yoxlanıldı, terminalın saatı geri qalıb.";
    private const string DecisionReason = "Kamera qeydi düzəlişi təsdiqləyir.";

    /// <summary>Gözləyən düzəliş operatorun ekranında GÖRÜNÜR — əvvəl heç yerdə görünmürdü.</summary>
    [Fact]
    public async Task A_pending_override_shows_up_in_the_dual_control_queue()
    {
        var f = new Fixture();
        await f.OperatorAppliesAnOverBudgetOverride();

        await f.Vm.LoadAsync();

        var row = Assert.Single(f.Vm.PendingOverrides);
        Assert.True(row.HasPendingOverride);
        Assert.Equal(Operator, row.OverrideOperatorId);
        Assert.Contains("saatı geri qalıb", row.OverrideReason, StringComparison.Ordinal);
        Assert.Contains("1 vaxt düzəlişi", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        // HR_Admin qayıdış təsdiqi VERMİR (kamera-only flag) — o bölmə ona doldurulmur.
        Assert.False(f.Vm.CanVerify);
        Assert.Empty(f.Vm.Rows);
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏT»: <c>can_approve_dual_control_override</c> flag-i olmayan aktor
    /// üçün cüt nəzarət sətri ÜMUMİYYƏTLƏ doldurulmur — deaktiv halda da göstərilmir.
    /// </summary>
    [Fact]
    public async Task Without_the_dual_control_permission_the_queue_is_not_populated()
    {
        var f = new Fixture(denyDualControl: true);
        await f.OperatorAppliesAnOverBudgetOverride();

        await f.Vm.LoadAsync();

        Assert.False(f.Vm.CanSeeDualControlQueue);
        Assert.Empty(f.Vm.PendingOverrides);
        // Adi təsdiq növbəsi isə İŞLƏMƏYƏ DAVAM EDİR — iki qapı bir-birindən asılı deyil.
        Assert.Single(f.Vm.Rows);
    }

    /// <summary>
    /// YÜKDAŞIYAN TEST. İkinci şəxsin təsdiqi <c>ApproveOverrideAsync</c>-ə HƏQİQƏTƏN gedir
    /// və düzəliş qüvvəyə minir. Əvvəl bu metodun heç bir çağıranı yox idi.
    /// </summary>
    [Fact]
    public async Task The_second_person_can_approve_the_override_from_the_queue()
    {
        var f = new Fixture();
        await f.OperatorAppliesAnOverBudgetOverride();
        await f.Vm.LoadAsync();

        f.AnswerDualControlWith(Approver, "1234", DecisionReason);
        await f.Vm.ApproveOverrideCommand.ExecuteAsync(f.Vm.PendingOverrides.Single());

        var stored = f.Repo.All.Values.Single();
        Assert.True(stored.Override!.IsEffective);
        Assert.Equal(Approver, stored.Override.ApprovedBy);
        Assert.Empty(f.Vm.PendingOverrides);
    }

    /// <summary>Rədd — orijinal vaxt qüvvədə qalır, düzəliş isə audit üçün SİLİNMİR.</summary>
    [Fact]
    public async Task The_second_person_can_reject_the_override_from_the_queue()
    {
        var f = new Fixture();
        await f.OperatorAppliesAnOverBudgetOverride();
        await f.Vm.LoadAsync();

        f.AnswerDualControlWith(Approver, "1234", "Kamera qeydi düzəlişi təsdiqləmir.");
        await f.Vm.RejectOverrideCommand.ExecuteAsync(f.Vm.PendingOverrides.Single());

        var stored = f.Repo.All.Values.Single();
        Assert.True(stored.Override!.IsRejected);
        Assert.False(stored.Override.IsEffective);
        Assert.Equal(Approver, stored.Override.RejectedBy);
    }

    /// <summary>
    /// PIN səhv olarsa QƏRAR VERİLMİR. Siyahıdan ad seçmək ikinci şəxsin klaviaturanın
    /// önündə olduğunu SÜBUT ETMİR — sübut PIN-dir.
    /// </summary>
    [Fact]
    public async Task A_wrong_pin_blocks_the_decision()
    {
        var f = new Fixture();
        await f.OperatorAppliesAnOverBudgetOverride();
        await f.Vm.LoadAsync();

        f.AnswerDualControlWith(Approver, "0000", DecisionReason);
        await f.Vm.ApproveOverrideCommand.ExecuteAsync(f.Vm.PendingOverrides.Single());

        var stored = f.Repo.All.Values.Single();
        Assert.True(stored.Override!.IsPendingApproval);
        Assert.Contains("PIN yanlışdır", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Düzəlişi TƏTBİQ EDƏN operator təsdiqləyən namizədlər siyahısında GÖRÜNMÜR —
    /// özünü-təsdiq domendə onsuz da qadağandır, lakin işləməyəcək seçimi göstərmək
    /// istifadəçini dalana aparardı.
    /// </summary>
    [Fact]
    public async Task The_operator_who_applied_the_override_is_not_offered_as_the_approver()
    {
        var f = new Fixture();
        await f.OperatorAppliesAnOverBudgetOverride();
        await f.Vm.LoadAsync();

        f.AnswerDualControlWith(Approver, "1234", DecisionReason);
        await f.Vm.ApproveOverrideCommand.ExecuteAsync(f.Vm.PendingOverrides.Single());

        Assert.NotNull(f.OfferedCandidates);
        Assert.DoesNotContain(f.OfferedCandidates!, c => c.Id == Operator);
        Assert.Contains(f.OfferedCandidates!, c => c.Id == Approver);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private sealed class Fixture
    {
        public Fixture(bool denyDualControl = false)
        {
            var clock = Clock;
            Leaves = new LeaveVerificationUseCase(
                Repo, clock, new NoopDispatcher(), new NoopAudit(),
                new FineIssuanceUseCase(new StubFineRepo(), new NoopDispatcher(), clock, new NoopAudit(), new AllowAllPermissions()),
                new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
                new AllowAllPermissions(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

            // ROLLAR REAL KATALOQA GÖRƏ SEÇİLİB (PermissionCatalog):
            //   • `can_verify_returns` — KAMERA-ONLY (yalnız CameraOperator),
            //   • `can_approve_dual_control_override` — YALNIZ HrAdmin.
            // İkisi anti-fraud qaydasına görə eyni adamda toplana bilmir, ona görə cüt
            // nəzarət testləri HR_Admin aktoru ilə, «görmək = səlahiyyət» testi isə
            // Kamera Operatoru ilə işləyir.
            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var tenantScope = TenantScope.ForTests(Tenant);
            OperatorStoreScope = StoreScope.ForTests(tenantScope, Store);

            if (denyDualControl)
                actor.SetAuthenticatedActor(
                    Operator, SystemRole.CameraOperator, tenantScope,
                    StoreScope.ForTests(tenantScope, Store));
            else
                actor.SetAuthenticatedActor(
                    Approver, SystemRole.HrAdmin, tenantScope, StoreScope.AllStores(tenantScope));
#pragma warning restore CS0618

            // Y-04: `PinAuthUseCase` artıq tenant scope-suz işləmir. ViewModel köhnə
            // (scope-suz) overload-u çağırır və scope-u `IAmbientTenantContext`-dən alır —
            // produksiyada bu port DI-dan gəlir, ona görə qoşqu da eyni yolu qurur.
            // Kontekst verilməsəydi çağırış FAIL-CLOSED atardı (əvvəlki sükutlu
            // `TenantScope.Root` davranışı məhz düzəldilən qüsurdur).
            var pinAuth = new PinAuthUseCase(
                new FakeCredentials(), new FakeHasher(), new FakeTotp(), new NoopAudit(), clock,
                ambientTenant: new CurrentActorAmbientTenantContext(actor));

            Vm = new LeaveVerificationQueueViewModel(
                Leaves, Repo, new FakeDirectory(), clock, pinAuth, actor,
                NullLogger<LeaveVerificationQueueViewModel>.Instance);

            // Pəncərəsiz mühitdə modal açıla bilmir — YALNIZ dialoq nöqtəsi əvəzlənir.
            Vm.ShowDualControlPrompt = (_, _, _, candidates, _) =>
            {
                OfferedCandidates = candidates;
                return _answer;
            };
        }

        private DualControlWindow.DualControlResult? _answer;

        /// <summary>Vaxt İRƏLİLƏYİR: sabit saatla düzəliş deltası həmişə 0 olardı və heç
        /// vaxt cüt nəzarətə düşməzdi — yəni test yoxlamaq istədiyi halı yarada bilməzdi.</summary>
        public MutableClock Clock { get; } = new(T0);

        public InMemoryLeaveRepo Repo { get; } = new();
        public LeaveVerificationUseCase Leaves { get; }
        public StoreScope OperatorStoreScope { get; }
        public LeaveVerificationQueueViewModel Vm { get; }

        /// <summary>Dialoqa təklif edilmiş namizədlər — özünü-təsdiq testində yoxlanılır.</summary>
        public IReadOnlyList<(Guid Id, string Name)>? OfferedCandidates { get; private set; }

        public void AnswerDualControlWith(Guid approverId, string pin, string reason)
            => _answer = new DualControlWindow.DualControlResult(approverId, pin, reason);

        /// <summary>
        /// STEP 1 → STEP 2 → 40 dəqiqəlik (hədddən BÖYÜK) vaxt düzəlişi. Nəticədə sətir
        /// «ikinci təsdiq gözləyir» halına düşür.
        /// </summary>
        public async Task OperatorAppliesAnOverBudgetOverride()
        {
            Clock.Now = T0;
            await Leaves.OpenLeaveAsync(Tenant, Employee, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(30));

            Clock.Now = T0.AddMinutes(45);
            await Leaves.ClaimReturnAsync(Tenant, Employee);

            // Operator faktiki qayıdışı T0+5 kimi göstərir; sistem vaxtı T0+50-dir →
            // delta 45 dəq ≥ 30 dəq həddi → CÜT NƏZARƏT tələb olunur.
            Clock.Now = T0.AddMinutes(50);
            var request = Repo.All.Values.Single();
            var applied = await Leaves.ApplyOverrideAsync(
                OperatorStoreScope, Tenant, request.Id, Operator,
                overriddenTime: T0.AddMinutes(5),
                reason: OverrideReason);

            Assert.Equal(LeaveVerificationOutcome.Ok, applied.Outcome);
            Assert.True(Repo.All.Values.Single().Override!.IsPendingApproval);

            Clock.Now = T0.AddMinutes(55);
        }
    }

    private sealed class InMemoryLeaveRepo : ILeaveRequestRepository
    {
        public ConcurrentDictionary<Guid, LeaveRequestAggregate> All { get; } = new();

        public Task<LeaveRequestAggregate?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult(All.Values.FirstOrDefault(r => r.TenantId == t && r.EmployeeId == e && r.Status.IsOpen()));
        public Task<LeaveRequestAggregate?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => GetOpenForEmployeeAsync(t, e, ct);
        public Task<LeaveRequestAggregate?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<IReadOnlyList<LeaveRequestAggregate>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> stores, CancellationToken ct = default)
            => ListAwaitingVerificationAsync(t, stores, ct);
        public Task<IReadOnlyList<LeaveRequestAggregate>> ListAwaitingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> stores, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequestAggregate>>(
                All.Values
                   .Where(r => r.TenantId == t)
                   .Where(r => r.Status is LeaveStatus.PendingReturnVerification or LeaveStatus.TimeoutEscalated)
                   .Where(r => stores.Count == 0 || stores.Contains(r.StoreId))
                   .ToList());
        public Task SaveAsync(LeaveRequestAggregate r, CancellationToken ct = default)
        { All[r.Id] = r; return Task.CompletedTask; }
    }

    private sealed class FakeDirectory : IEmployeeDirectory
    {
#pragma warning disable CS0618
        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeSummary>>(new List<EmployeeSummary>
            {
                new(Employee, "İşçi Test", SystemRole.Seller, "Satıcı", Store),
                new(Operator, "Operator Test", SystemRole.CameraOperator, "Kamera", Store),
                new(Approver, "Təsdiqləyən Test", SystemRole.HrAdmin, "HR", Store),
            });
#pragma warning restore CS0618
    }

    /// <summary>PIN «1234»-dür; başqa hər şey yanlışdır (PIN qapısının testi üçün).</summary>
    private sealed class FakeCredentials : IEmployeeCredentialsStore
    {
#pragma warning disable CS0618
        public Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<EmployeeCredentials?>(
                new EmployeeCredentials(employeeId, "hash:1234", null, 0, null, false));
        public Task UpdateAttemptsAsync(Guid e, int failed, DateTimeOffset? locked, CancellationToken ct = default)
            => Task.CompletedTask;
#pragma warning restore CS0618
    }

    private sealed class FakeHasher : IPinHasher
    {
        public string Hash(string pin) => "hash:" + pin;
        public bool Verify(string pin, string hash) => hash == "hash:" + pin;
        public bool IsUsingCurrentPepper(string hash) => true;
    }

    private sealed class FakeTotp : ITotpVerifier
    {
        public bool Verify(string secret, string code) => true;
    }

    private sealed class StubFineRepo : IFineRepository
    {
#pragma warning disable CS0618
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine f, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning restore CS0618
    }

    internal sealed class MutableClock : IServerClock
    {
        public MutableClock(DateTimeOffset now) => Now = now;
        public DateTimeOffset Now { get; set; }
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent e, CancellationToken ct = default) => Task.CompletedTask;
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AllowAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }
}
