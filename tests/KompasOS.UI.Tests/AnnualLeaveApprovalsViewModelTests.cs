using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Leaves;
using Microsoft.Extensions.Logging.Abstractions;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

#pragma warning disable CS0618

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-28 — HR illik məzuniyyət təsdiq ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>AnnualLeaveUseCase</c>, Postgres repository-si və
/// <c>can_manage_leave_balances</c> flag-i tam hazır idi — LAKİN heç bir ekran onları
/// çağırmırdı. İşçinin kioskdan göndərdiyi illik məzuniyyət sorğusu bazaya düşür və orada
/// QALIRDI. Üstəlik təsdiq anında çıxılacaq gün sayı çağırandan gələn və heç yerdə
/// yoxlanmayan sərbəst rəqəm idi.
/// </para>
/// </summary>
public class AnnualLeaveApprovalsViewModelTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000028");
    private static readonly Guid Emp = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000028");
    private static readonly Guid Store = Guid.Parse("cccccccc-0000-0000-0000-000000000028");

    // 1–10 aprel 2026 → 8 iş günü (4–5 aprel həftəsonu), 10 təqvim günü.
    private static readonly DateOnly Start = new(2026, 4, 1);
    private static readonly DateOnly End = new(2026, 4, 10);
    private static readonly DateTimeOffset T0 = new(2026, 3, 15, 8, 0, 0, TimeSpan.Zero);

    private static (AnnualLeaveApprovalsViewModel Vm, Repo Repo) Build(
        bool hasPermission = true,
        bool withBalance = true,
        bool listThrows = false)
    {
        var repo = new Repo { ListThrows = listThrows };
        repo.AddPending(new AnnualLeaveRequest(Guid.NewGuid(), Tenant, Emp, Start, End, T0));
        if (withBalance)
            repo.SetBalance(new AnnualLeaveBalance(Tenant, Emp, 2026, 21m, 0m, UsedDays: 0m));

        var employees = new StubEmployees();
        employees.Add(Tenant, Emp, new DateOnly(2020, 1, 1), Store);

        var entitlements = new AnnualLeaveEntitlementService(
            new DefaultOnlySystemLimits(), employees, repo, new StubShiftMatrix());
        var useCase = new AnnualLeaveUseCase(
            repo, new FixedClock(), new NoopEvents(), new NoopAudit(), entitlements);

        var actor = new CurrentActorContext();
        var tenantScope = TenantScope.ForTests(Tenant);
        actor.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.HrAdmin, tenantScope, StoreScope.AllStores(tenantScope));
        if (!hasPermission)
            actor.SetOverrides(
                new HashSet<Permission>(),
                new HashSet<Permission> { Permission.CanManageLeaveBalances });

        var vm = new AnnualLeaveApprovalsViewModel(
            useCase, entitlements, repo, new StubDirectory(Emp, Store),
            actor, NullLogger<AnnualLeaveApprovalsViewModel>.Instance);
        return (vm, repo);
    }

    // ─────────────── yükləmə ───────────────

    /// <summary>Sorğu ekranda GÖRÜNÜR — Y-28-dən əvvəl heç bir ekran onu oxumurdu.</summary>
    [Fact]
    public async Task Pending_requests_are_listed_with_the_computed_day_count()
    {
        var (vm, _) = Build();

        await vm.LoadAsync();

        var row = Assert.Single(vm.Pending);
        Assert.Equal("Test İşçi", row.EmployeeName);
        Assert.Equal(8m, row.ComputedDays);           // iş günləri, təqvim günü deyil
        Assert.Equal(Store, row.EmployeeStoreId);
    }

    /// <summary>
    /// Balans sətri yoxdursa «0 gün» YAZILMIR — o, işçiyə məzuniyyətini yandırdığını
    /// deyərdi, halbuki sətir sadəcə açılmayıb.
    /// </summary>
    [Fact]
    public async Task Missing_balance_row_is_not_shown_as_zero_days()
    {
        var (vm, _) = Build(withBalance: false);

        await vm.LoadAsync();

        var row = Assert.Single(vm.Pending);
        Assert.Equal("hüquq sətri açılmayıb", row.BalanceText);
        Assert.DoesNotContain("0", row.BalanceText);
    }

    /// <summary>
    /// Oxu xətası SÜKUTLA boş siyahıya çevrilmir: «sorğu yoxdur» ilə «oxuya bilmədik»
    /// fərqlidir və ikincisi görünməsə işçinin sorğusu izsiz itər.
    /// </summary>
    [Fact]
    public async Task Read_failure_is_surfaced_instead_of_an_empty_list()
    {
        var (vm, _) = Build(listThrows: true);

        await vm.LoadAsync();

        Assert.Empty(vm.Pending);
        Assert.NotNull(vm.StatusMessage);
        Assert.Contains("oxunmadı", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── qərar ───────────────

    /// <summary>Gün sayı boş buraxılanda hesablanan tam say çıxılır.</summary>
    [Fact]
    public async Task Approving_without_a_manual_count_deducts_the_computed_days()
    {
        var (vm, repo) = Build();
        await vm.LoadAsync();

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(8m, repo.Consumed);
        Assert.Empty(vm.Pending);   // siyahı qərardan sonra yenilənir
    }

    /// <summary>
    /// Canlı QA (2026-09-28): qərardan sonra siyahı birinci sətri avtomatik seçirdi, «Təsdiqlə»
    /// aktiv qalırdı və ikinci klik BAŞQA işçinin sorğusunu təsdiqlədi. İndi qərardan sonra seçim
    /// boşdur — ikinci klik heç kimi təsdiqləmir, səbəb deyilir.
    /// </summary>
    [Fact]
    public async Task A_second_click_after_a_decision_does_not_approve_the_next_person()
    {
        var (vm, repo) = Build();
        var other = new AnnualLeaveRequest(Guid.NewGuid(), Tenant, Guid.NewGuid(), Start, End, T0);
        repo.AddPending(other);
        await vm.LoadAsync();
        vm.Selected = vm.Pending.First(r => r.Request.EmployeeId == Emp);

        await vm.ApproveCommand.ExecuteAsync(null);
        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Null(vm.Selected);
        Assert.Equal(AnnualLeaveStatus.PendingApproval, other.Status);
        Assert.Equal(8m, repo.Consumed);
        Assert.Equal("Əvvəlcə sorğu seçin.", vm.StatusMessage);
    }

    [Fact]
    public async Task Hr_may_deduct_fewer_days()
    {
        var (vm, repo) = Build();
        await vm.LoadAsync();
        vm.ManualDaysText = "4.5";

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(4.5m, repo.Consumed);
    }

    /// <summary>
    /// Aralığın izah etdiyindən ÇOX gün yazmaq balansa TOXUNMUR və səbəb HR-ə göstərilir.
    /// Səssiz kiçiltmə «təsdiqlədim» deyib fərqli rəqəm yazardı.
    /// </summary>
    [Fact]
    public async Task Deducting_more_than_the_range_is_refused_with_a_reason()
    {
        var (vm, repo) = Build();
        await vm.LoadAsync();
        vm.ManualDaysText = "200";

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(0m, repo.Consumed);
        Assert.Contains("çoxdur", vm.StatusMessage!, StringComparison.Ordinal);
        Assert.Single(vm.Pending);   // sorğu HƏLƏ təsdiq gözləyir
    }

    /// <summary>Rədd üçün səbəb məcburidir — səbəbsiz rədd audit sətrini mənasız edərdi.</summary>
    [Fact]
    public async Task Rejecting_without_a_reason_does_nothing()
    {
        var (vm, repo) = Build();
        await vm.LoadAsync();

        await vm.RejectCommand.ExecuteAsync(null);

        Assert.Single(vm.Pending);
        Assert.Equal(0m, repo.Consumed);
    }

    /// <summary>Xəstəlik icazəsi balansdan gün ÇIXARMIR, sənəd istinadı isə məcburidir.</summary>
    [Fact]
    public async Task Sick_leave_requires_a_document_and_never_touches_the_balance()
    {
        var (vm, repo) = Build();
        await vm.LoadAsync();

        await vm.ApproveAsSickCommand.ExecuteAsync(null);
        Assert.Single(vm.Pending);          // sənədsiz keçmədi

        vm.SickDocumentReference = "MED-2026-114";
        await vm.ApproveAsSickCommand.ExecuteAsync(null);

        Assert.Empty(vm.Pending);
        Assert.Equal(0m, repo.Consumed);    // balansdan gün ÇIXMADI
    }

    // ─────────────── səlahiyyət ───────────────

    /// <summary>
    /// «Görmək = səlahiyyət»: flag olmayanda qərar paneli GİZLƏNİR (XAML `Visibility`-si
    /// buna bağlıdır) və runtime-da da əməliyyat bloklanır — fərdi DENY override ekran
    /// açıq qalarkən qüvvəyə minə bilər.
    /// </summary>
    [Fact]
    public async Task Without_the_permission_the_decision_is_blocked_at_runtime_too()
    {
        var (vm, repo) = Build(hasPermission: false);
        await vm.LoadAsync();

        Assert.False(vm.CanDecide);

        await vm.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(0m, repo.Consumed);
        Assert.Single(vm.Pending);
        Assert.Contains("səlahiyyət", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── qoşqu ───────────────

    internal sealed class Repo : IAnnualLeaveRepository
    {
        private readonly ConcurrentDictionary<Guid, AnnualLeaveRequest> _all = new();
        private AnnualLeaveBalance? _balance;

        public bool ListThrows { get; init; }
        public decimal Consumed { get; private set; }

        public void AddPending(AnnualLeaveRequest r) => _all[r.Id] = r;
        public void SetBalance(AnnualLeaveBalance b) => _balance = b;

        public Task<IReadOnlyList<AnnualLeaveRequest>> ListPendingAsync(
            Guid tenantId, int limit = 200, CancellationToken ct = default)
        {
            if (ListThrows) throw new InvalidOperationException("baza qoşulmayıb");
            return Task.FromResult<IReadOnlyList<AnnualLeaveRequest>>(
                _all.Values.Where(r => r.Status == AnnualLeaveStatus.PendingApproval)
                    .OrderBy(r => r.StartDate).ToList());
        }

        public Task<AnnualLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(_all.TryGetValue(id, out var r) ? r : null);
        public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default)
            => Task.FromResult<AnnualLeaveRequest?>(null);
        public Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default)
            => Task.FromResult(_all.Values.FirstOrDefault(r =>
                r.EmployeeId == e && r.Status == AnnualLeaveStatus.PendingApproval && r.StartDate <= en && s <= r.EndDate));
        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default)
        { _all[r.Id] = r; return Task.CompletedTask; }
        /// <summary>
        /// Şərti keçid — REAL repo-nun predikatlı UPDATE-i ilə eyni davranış: bir sorğu
        /// YALNIZ BİR DƏFƏ qərar ala bilir. Sadəcə `true` qaytarmaq testləri paralel
        /// təsdiq yarışına qarşı KOR edərdi.
        /// <para>
        /// Yaddaşdakı aqreqat çağırandan ƏVVƏL mutasiya olunduğu üçün statusu ondan oxumaq
        /// olmur (obyekt eynidir) — ona görə qərar alınmış id-lər ayrıca saxlanılır.
        /// </para>
        /// </summary>
        public HashSet<Guid> DecidedIds { get; } = new();

        public Task<bool> TryMarkDecidedAsync(
            Guid t, AnnualLeaveRequest r, AnnualLeaveStatus expected, CancellationToken ct = default)
        {
            if (!DecidedIds.Add(r.Id)) return Task.FromResult(false);
            _all[r.Id] = r;
            return Task.FromResult(true);
        }

        public Task<bool> ConsumeBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        { Consumed += d; return Task.FromResult(true); }
        public Task RestoreBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        { Consumed -= d; return Task.CompletedTask; }
        public Task<AnnualLeaveBalance?> GetBalanceAsync(Guid t, Guid e, int y, CancellationToken ct = default)
            => Task.FromResult(_balance);
    }

    private sealed class StubDirectory : IEmployeeDirectory
    {
        private readonly IReadOnlyList<EmployeeSummary> _people;
        public StubDirectory(Guid employeeId, Guid storeId)
            => _people = new[]
            {
                new EmployeeSummary(employeeId, "Test İşçi", SystemRole.Seller, "Satıcı", storeId),
            };

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
            => Task.FromResult(_people);
    }

    private sealed class StubEmployees : IEmployeeRepository
    {
        private readonly ConcurrentDictionary<Guid, Employee> _byId = new();

        public void Add(Guid tenantId, Guid employeeId, DateOnly hireDate, Guid storeId)
            => _byId[employeeId] = new Employee(
                employeeId, tenantId, Position.CreateSystemRole(SystemRole.Seller),
                new EmployeeName("Test", "İşçi"), storeId: storeId, hasPin: true, hireDate: hireDate);

        public Task<Employee?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(_byId.TryGetValue(id, out var e) ? e : null);
        public Task<Employee?> GetByUsernameAsync(Guid t, string u, CancellationToken ct = default)
            => Task.FromResult<Employee?>(null);
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());
        public Task SaveAsync(Employee e, CancellationToken ct = default)
        { _byId[e.Id] = e; return Task.CompletedTask; }
        public Task UpdateCredentialsAsync(Guid id, string? p, string? pin, int v, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<(string?, int)>((null, 1));
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
