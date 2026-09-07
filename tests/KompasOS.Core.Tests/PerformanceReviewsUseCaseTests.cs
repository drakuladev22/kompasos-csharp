using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Performance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class PerformanceReviewsUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<KpiDefinition> Catalog = new[]
    {
        new KpiDefinition("QUALITY", "Keyfiyyət"),
        new KpiDefinition("TIMELINESS", "Vaxtlılıq"),
    };

    [Fact]
    public async Task Self_Review_Blocked_Before_DB()
    {
        var (uc, _, reviews, _, _) = MakeUc();
        var hrAdmin = Guid.NewGuid();

        await Assert.ThrowsAsync<SelfReviewNotAllowedException>(() =>
            uc.SubmitReviewAsync(Tenant, hrAdmin, hrAdmin, "2026-Q1",
                new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null));

        Assert.Empty(reviews.Saved);
    }

    [Fact]
    public async Task Hierarchy_Guard_Rejects_Peer_Review()
    {
        var (uc, employees, _, _, _) = MakeUc();
        var actor = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.HrAdmin); // eyni pillə

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
                new Dictionary<string, int> { ["QUALITY"] = 5 }, notes: null));
    }

    [Fact]
    public async Task Hierarchy_Guard_Rejects_Bottom_Up_Review()
    {
        var (uc, employees, _, _, _) = MakeUc();
        var actor = employees.Add(SystemRole.Seller);
        var subject = employees.Add(SystemRole.HrAdmin); // yuxarı pillə

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
                new Dictionary<string, int> { ["QUALITY"] = 3 }, notes: null));
    }

    // ─────────────────── SEC-008 tenant izolyasiyası ───────────────────
    // Əvvəl `TenantIsolationRegressionTests`-də BOŞ GÖVDƏLİ «Skip» marker idi
    // («Batch B refactor: PerformanceReviewsUseCase TenantScope alanda aktivləşir»).
    // Refaktor edilib — UC `tenantId`-ni hər reyestr çağırışına ötürür — testi yox idi.

    [Fact]
    public async Task Cross_Tenant_Subject_Cannot_Be_Reviewed()
    {
        var (uc, employees, reviews, _, notifier) = MakeUc();
        var otherTenant = new Guid("44444444-4444-4444-4444-444444444444");
        var actor = employees.Add(SystemRole.HrAdmin);                  // A şirkəti
        var foreignSubject = employees.Add(SystemRole.Seller, otherTenant); // B şirkəti

        // Hierarxiya baxımından HrAdmin → Seller icazəlidir; rədd YALNIZ tenant sərhədinə görədir.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.SubmitReviewAsync(Tenant, actor.Id, foreignSubject.Id, "2026-Q1",
                new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null));

        Assert.Empty(reviews.Saved);
        Assert.Equal(0, notifier.Count);
    }

    [Fact]
    public async Task Cross_Tenant_Actor_Cannot_Review_In_Another_Company()
    {
        var (uc, employees, reviews, _, _) = MakeUc();
        var otherTenant = new Guid("44444444-4444-4444-4444-444444444444");
        var foreignActor = employees.Add(SystemRole.HrAdmin, otherTenant);
        var subject = employees.Add(SystemRole.Seller);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SubmitReviewAsync(Tenant, foreignActor.Id, subject.Id, "2026-Q1",
                new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null));

        Assert.Empty(reviews.Saved);
    }

    [Fact]
    public async Task Unknown_Kpi_Silently_Dropped()
    {
        var (uc, employees, reviews, _, notifier) = MakeUc();
        var actor = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);

        var review = await uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
            new Dictionary<string, int> { ["QUALITY"] = 4, ["INVENTED_KPI"] = 5 }, notes: "yaxşı");

        Assert.Single(review.Ratings);
        Assert.True(review.Ratings.ContainsKey("QUALITY"));
        Assert.Equal(1, notifier.Count);
    }

    [Fact]
    public async Task All_Unknown_Kpi_Throws()
    {
        var (uc, employees, _, _, _) = MakeUc();
        var actor = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
                new Dictionary<string, int> { ["INVENTED"] = 5 }, notes: null));
    }

    [Fact]
    public async Task Repeat_Submission_Updates_Existing()
    {
        var (uc, employees, reviews, _, _) = MakeUc();
        var actor = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);

        var first = await uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
            new Dictionary<string, int> { ["QUALITY"] = 3 }, notes: "ilkin");
        var second = await uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
            new Dictionary<string, int> { ["QUALITY"] = 5 }, notes: "düzəldi");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(5, second.Ratings["QUALITY"]);
        Assert.Equal("düzəldi", second.Notes);
    }

    [Fact]
    public async Task Untrusted_Clock_Blocks_Submission()
    {
        var (uc, employees, _, _, _) = MakeUc(trust: TimeTrustLevel.Untrusted);
        var actor = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
                new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null));
    }

    [Fact]
    public async Task ListOwn_Requires_No_Permission()
    {
        var (uc, employees, reviews, _, _) = MakeUc();
        var actor = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);
        await uc.SubmitReviewAsync(Tenant, actor.Id, subject.Id, "2026-Q1",
            new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null);

        var own = await uc.ListOwnAsync(Tenant, subject.Id);
        Assert.Single(own);
    }

    // ─────────────── köməkçilər ───────────────
    private static (PerformanceReviewsUseCase uc, EmployeeRepo employees, FakeReviewRepo reviews,
        CapturingAudit audit, FakeNotifier notifier) MakeUc(
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        var employees = new EmployeeRepo();
        var reviews = new FakeReviewRepo();
        var catalog = new StaticCatalog();
        var notifier = new FakeNotifier();
        var audit = new CapturingAudit();
        var uc = new PerformanceReviewsUseCase(
            reviews, employees, catalog, notifier,
            new StaticClock(T0, trust), audit, new NoopDispatcher(), AlwaysAllowPermissions.Instance);
        return (uc, employees, reviews, audit, notifier);
    }

    /// <summary>
    /// TENANT-AWARE saxta reyestr — açar <c>(tenantId, employeeId)</c>, real
    /// <c>SupabaseEmployeeRepository</c>-dəki <c>WHERE tenant_id = @t AND id = @id</c> kimi.
    /// Əvvəl açar yalnız <c>employeeId</c> idi və tenant parametri sükutla atılırdı.
    /// </summary>
    private sealed class EmployeeRepo : IEmployeeRepository
    {
        private readonly ConcurrentDictionary<(Guid Tenant, Guid Id), Employee> _byId = new();
        public Employee Add(SystemRole role, Guid? tenantId = null)
        {
            var e = new Employee(Guid.NewGuid(), tenantId ?? Tenant, Position.CreateSystemRole(role),
                new EmployeeName("T", role.ToString()), storeId: Guid.NewGuid(), hasPin: true);
            _byId[(e.TenantId, e.Id)] = e;
            return e;
        }
        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(_byId.TryGetValue((tenantId, employeeId), out var e) ? e : null);
        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default)
            => Task.FromResult<Employee?>(null);
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());
        public Task SaveAsync(Employee employee, CancellationToken ct = default)
        { _byId[(employee.TenantId, employee.Id)] = employee; return Task.CompletedTask; }
        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<(string?, int)>((null, 1));
    }

    private sealed class FakeReviewRepo : IPerformanceReviewRepository
    {
        public List<PerformanceReview> Saved { get; } = new();
        public Task<PerformanceReview?> GetAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default)
            => Task.FromResult(Saved.FirstOrDefault(r =>
                r.TenantId == tenantId && r.EmployeeId == employeeId && r.Period == period));
        public Task SaveAsync(PerformanceReview review, CancellationToken ct = default)
        {
            var existing = Saved.FindIndex(r => r.Id == review.Id);
            if (existing >= 0) Saved[existing] = review; else Saved.Add(review);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PerformanceReview>>(
                Saved.Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId).ToList());
    }

    private sealed class StaticCatalog : IKpiCatalogProvider
    {
        public Task<IReadOnlyList<KpiDefinition>> GetKpiCatalogAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult(Catalog);
    }

    private sealed class FakeNotifier : IPerformanceReviewNotifier
    {
        public int Count { get; private set; }
        public Task NotifyReviewRecordedAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default)
        { Count++; return Task.CompletedTask; }
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class CapturingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }
}
