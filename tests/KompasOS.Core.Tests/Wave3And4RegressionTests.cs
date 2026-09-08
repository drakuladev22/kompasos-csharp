#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Licensing;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Exports;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Jobs;
using KompasOS.Core.Domain.Licensing;
using KompasOS.Core.Domain.Performance;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Wave 3 + Wave 4 regression suite.
/// (A) Konkurentlik — Python-era stability guard.
/// (B) Audit propagation — audit istisnası UDULMUR.
/// (C) Struktur anti-fraud zəmanətləri.
/// (D) Time-of-check — untrusted clock kritik yollarda BLOKLAYIR.
/// (E) Boş-input regression.
/// (F) Struktur port zəmanətləri.
/// </summary>
public class Wave3And4RegressionTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Store  = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── (A) KONKURENTLİK ─────────────────────────── //

    [Fact]
    public async Task PerformanceReviews_ConcurrentSubmissions_UpsertsWithoutRace()
    {
        var reviews = new ConcurrentReviewRepo();
        var employees = new SingleReviewerRepo();
        var reviewer = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);
        var catalog = new StaticKpiCatalog(new KpiDefinition("QUALITY", "Keyfiyyət"));
        var audit = new ConcurrentAuditRecorder();
        var uc = new PerformanceReviewsUseCase(
            reviews, employees, catalog, new NoopReviewNotifier(),
            new FixedClock(T0), audit, new NoopDispatcher(), AlwaysAllowPermissions.Instance);

        const int workers = 32;
        var tasks = Enumerable.Range(0, workers).Select(i => Task.Run(() =>
            uc.SubmitReviewAsync(Tenant, reviewer.Id, subject.Id, "2026-Q2",
                new Dictionary<string, int> { ["QUALITY"] = (i % 5) + 1 }, notes: $"iter-{i}")));
        await Task.WhenAll(tasks);

        var unique = reviews.Snapshot()
            .Where(r => r.TenantId == Tenant && r.EmployeeId == subject.Id && r.Period == "2026-Q2")
            .Select(r => r.Id).Distinct().Count();
        Assert.Equal(1, unique);
        Assert.Equal(workers, audit.Actions.Count);
    }

    [Fact]
    public async Task SupportChat_ConcurrentMessages_RegisterAtomicPerSuccess()
    {
        var tickets = new ConcurrentTicketRepo();
        var throttle = new AtomicThrottleRepo();
        var perms = new AlwaysAllowPerms();
        var uc = new SupportChatUseCase(tickets, throttle, new FixedClock(T0), perms, new NoopAudit());

        var actor = Guid.NewGuid();
        var tasks = Enumerable.Range(0, 10).Select(i => Task.Run(() =>
            uc.SendAsync(Tenant, actor, "Konkurentlik mesajı " + i))).ToArray();
        var results = await Task.WhenAll(tasks);

        var ok = results.Count(r => r.Outcome == SupportChatOutcome.Ok);
        Assert.Equal(10, ok);
        Assert.Equal(ok, throttle.RegisterCount);
    }

    [Fact]
    public async Task JobRunner_ConcurrentAcquire_OnlyOneWorkerWins()
    {
        var repo = new SingleAcquireRepo();
        var audit = new ConcurrentAuditRecorder();
        var executed = 0;

        var runners = Enumerable.Range(0, 8).Select(i =>
        {
            var runner = new JobRunnerUseCase(repo, new StaticJobLimits(new JobRunnerSettings(3, 30, 3, 15)),
                new FixedClock(T0), audit, instanceId: $"NODE-{i}");
            runner.Register(new ScheduledJob("NIGHTLY_REPORT",
                (_, _) => { Interlocked.Increment(ref executed); return Task.FromResult<string?>("ok"); },
                JobCadence.Daily, JobWeight.Light));
            return runner;
        }).ToArray();

        var tasks = runners.Select(r => Task.Run(() => r.RunDueAsync(Tenant, includeHeavy: true)));
        await Task.WhenAll(tasks);

        Assert.Equal(1, repo.AcquireGrants);
        Assert.Equal(1, executed);
    }

    [Fact]
    public async Task BehaviorBaseline_ConcurrentRefresh_NoCorruption()
    {
        var emp1 = Guid.NewGuid(); var emp2 = Guid.NewGuid(); var emp3 = Guid.NewGuid();
        var history = new StaticCheckInHistory(new[]
        {
            new CheckInObservation(emp1, Store, T0, 540d),
            new CheckInObservation(emp2, Store, T0, 545d),
            new CheckInObservation(emp3, Store, T0, 550d),
        });
        var repo = new ConcurrentBaselineRepo();
        var uc = new BehaviorBaselineUseCase(
            history, repo, new StaticBaselineLimits(30),
            new FixedClock(T0), new NoopAudit());

        var reports = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            Task.Run(() => uc.RecalculateAllAsync(Tenant))));

        foreach (var r in reports)
            Assert.Equal(3, r.EmployeesUpdated);
        Assert.Equal(3, repo.SavedCount);
    }

    // ─────────────────────────── (B) AUDIT PROPAGATION ─────────────────────────── //

    [Fact]
    public async Task PerformanceReviews_ThrowsIfAuditFails()
    {
        var reviews = new ConcurrentReviewRepo();
        var employees = new SingleReviewerRepo();
        var reviewer = employees.Add(SystemRole.HrAdmin);
        var subject = employees.Add(SystemRole.Seller);
        var uc = new PerformanceReviewsUseCase(
            reviews, employees,
            new StaticKpiCatalog(new KpiDefinition("QUALITY", "K")),
            new NoopReviewNotifier(),
            new FixedClock(T0), new ThrowingAudit(), new NoopDispatcher(), AlwaysAllowPermissions.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.SubmitReviewAsync(Tenant, reviewer.Id, subject.Id, "2026-Q2",
                new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null));
    }

    [Fact]
    public async Task AuditQuery_SearchWritesItsOwnAuditRow()
    {
        var reader = new StaticAuditReader(Array.Empty<AuditEntry>());
        var perms = new AlwaysAllowPerms();
        var audit = new ConcurrentAuditRecorder();
        var uc = new AuditQueryUseCase(reader, audit, new FixedClock(T0), perms);

        var actor = Guid.NewGuid();
        var result = await uc.SearchAsync(TenantScope.Create(Guid.NewGuid()), actor);

        Assert.Equal(AuditQueryOutcome.Ok, result.Outcome);
        Assert.Contains(audit.Actions, a => a.StartsWith("AUDIT_LOG_VIEWED:"));
    }

    [Fact]
    public async Task ExportPreflight_Rejects_IfReasonTooShort()
    {
        var repo = new NoopCorrectionRepo();
        var perms = new AlwaysAllowPerms();
        var uc = new ExportPreflightUseCase(repo, new NoopAudit(), new FixedClock(T0), perms);

        var result = await uc.RecordCorrectionAsync(Tenant, Guid.NewGuid(),
            employeeId: Guid.NewGuid(), targetDate: new DateOnly(2026, 5, 15),
            fieldCode: "worked_days", oldValue: "20", newValue: "22",
            reason: "az söz");

        Assert.Equal(ExportCorrectionOutcome.ReasonTooShort, result.Outcome);
    }

    // ─────────────────────────── (C) STRUKTUR ANTI-FRAUD ─────────────────────────── //

    [Fact]
    public async Task PerformanceReviews_SelfReview_RejectedByBothUseCaseAndAggregate()
    {
        var reviews = new ConcurrentReviewRepo();
        var employees = new SingleReviewerRepo();
        var hr = employees.Add(SystemRole.HrAdmin);
        var uc = new PerformanceReviewsUseCase(
            reviews, employees,
            new StaticKpiCatalog(new KpiDefinition("QUALITY", "K")),
            new NoopReviewNotifier(),
            new FixedClock(T0), new NoopAudit(), new NoopDispatcher(), AlwaysAllowPermissions.Instance);
        await Assert.ThrowsAsync<SelfReviewNotAllowedException>(() =>
            uc.SubmitReviewAsync(Tenant, hr.Id, hr.Id, "2026-Q2",
                new Dictionary<string, int> { ["QUALITY"] = 5 }, notes: null));
        Assert.Empty(reviews.Snapshot());

        Assert.Throws<SelfReviewNotAllowedException>(() =>
            new PerformanceReview(Guid.NewGuid(), Tenant, hr.Id, hr.Id, "2026-Q2",
                new Dictionary<string, int> { ["QUALITY"] = 4 }, notes: null,
                createdAt: T0, updatedAt: T0));
    }

    [Fact]
    public async Task FaceControl_CameraUnavailable_ManualApprovalRequired_NotSilentPin()
    {
        var audit = new ConcurrentAuditRecorder();
        var uc = new FaceControlUseCase(new UnavailableFace(), new FixedClock(T0), audit);
        var decision = await uc.VerifyAsync(Guid.NewGuid(), FaceGatePoint.Login);
        Assert.Equal(FaceGateOutcome.ManualApprovalRequired, decision.Outcome);
        Assert.False(decision.AllowsOperation);
        Assert.Contains(audit.Actions, a => a.Contains("camera_unavailable"));
    }

    [Fact]
    public async Task FaceDuplicates_DoesNotDelete_OnlySignals()
    {
        var vec = new float[] { 0.1f, 0.2f, 0.3f };
        var e1 = new Guid("11111111-1111-1111-1111-111111111111");
        var e2 = new Guid("22222222-2222-2222-2222-222222222222");
        var reader = new ReadOnlyProfileReader(
            new FaceProfileSnapshot(e1, Store, vec),
            new FaceProfileSnapshot(e2, Store, vec));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Single(findings);
        Assert.All(typeof(IFaceProfileReader).GetMethods(),
            m => Assert.DoesNotContain("Delete", m.Name, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("silinmir", findings[0].DetailAz);
    }

    [Fact]
    public void CameraOnly_Permissions_NotDefaultForStoreManager_Or_Seller()
    {
        foreach (var flag in PermissionCatalog.CameraOnlyPermissions)
        {
            var descriptor = PermissionCatalog.ByPermission[flag];
            Assert.DoesNotContain(SystemRole.StoreManager, descriptor.DefaultRoles);
            Assert.DoesNotContain(SystemRole.Seller, descriptor.DefaultRoles);
        }
    }

    [Fact]
    public void SyncConflicts_Resolve_Requires_CameraOnly_Flag_Which_StoreManager_Cannot_Hold()
    {
        var descriptor = PermissionCatalog.ByPermission[Permission.CanResolveSyncConflicts];
        // K-05: bu flag canli bazada `is_camera_only` DEYIL, `excludes_camera_role`-dur --
        // yeni kamera operatoru onu HEC VAXT dasiya bilmez. Magaza-pilleli qadaga ise
        // `is_anti_fraud`-dan gelir.
        Assert.True(descriptor.IsAntiFraud);
        Assert.True(descriptor.ExcludesCameraRole);
        Assert.False(descriptor.IsCameraOnly);
        Assert.DoesNotContain(SystemRole.StoreManager, descriptor.DefaultRoles);
    }

    [Fact]
    public void Fine_CameraOnly_Flags_NotDefaultForStoreManager_Or_Seller()
    {
        foreach (var perm in new[]
        {
            Permission.CanPublishFines,
            Permission.CanIssueFines,
            Permission.CanVerifyReturns,
            Permission.CanOverrideReturnTime,
        })
        {
            var d = PermissionCatalog.ByPermission[perm];
            Assert.True(d.IsAntiFraud, $"{perm} anti-fraud olmalidir.");
            Assert.DoesNotContain(SystemRole.StoreManager, d.DefaultRoles);
            Assert.DoesNotContain(SystemRole.Seller, d.DefaultRoles);
        }
    }

    // ─────────────────────────── (D) TIME-OF-CHECK ─────────────────────────── //

    [Fact]
    public async Task LicenseStatus_UntrustedClock_ThrowsIfNoCache_NotSilentActive()
    {
        var repo = new ThrowIfCalledLicenseRepo();
        var clock = new FixedClock(T0, TimeTrustLevel.Untrusted);
        var uc = new LicenseStatusUseCase(repo, clock, new NoopAudit());
        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.GetStatusAsync(Tenant));
        Assert.Equal(0, repo.CallCount);
    }

    [Fact]
    public async Task FineManagement_UntrustedClock_BlocksPublishBatch()
    {
        var repo = new ScratchFineRepo();
        var perms = new AlwaysAllowPerms();
        var audit = new ConcurrentAuditRecorder();
        var uc = new FineManagementUseCase(
            repo, new NoopFineBatchQueries(), perms,
            new FixedClock(T0, TimeTrustLevel.Untrusted),
            new NoopDispatcher(), audit, new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.PublishBatchAsync(Tenant, Guid.NewGuid(), Store));
        Assert.Contains(audit.Actions, a => a.Contains("untrusted_clock"));
    }

    [Fact]
    public async Task AuditQuery_UntrustedClock_ReturnsUntrustedClockAndAudits()
    {
        var reader = new StaticAuditReader(Array.Empty<AuditEntry>());
        var perms = new AlwaysAllowPerms();
        var audit = new ConcurrentAuditRecorder();
        var uc = new AuditQueryUseCase(reader, audit,
            new FixedClock(T0, TimeTrustLevel.Untrusted), perms);
        var result = await uc.SearchAsync(TenantScope.Create(Guid.NewGuid()), Guid.NewGuid());
        Assert.Equal(AuditQueryOutcome.UntrustedClock, result.Outcome);
        Assert.Contains(audit.Actions, a => a == "audit.view.untrusted_clock");
    }

    // ─────────────────────────── (E) REGRESSION — BOŞ INPUT ─────────────────────────── //

    [Fact]
    public void PairCorrelation_EmptyInput_DoesNotDivideByZero()
    {
        var findings = PairCorrelationAnalyzer.FindPairs(
            Array.Empty<EmployeeDailyCheckIn>(),
            minSharedDays: 3, syncMinutes: 5, thresholdPercent: 70);
        Assert.Empty(findings);
    }

    [Fact]
    public void PairCorrelation_SingleEmployee_ReturnsEmpty()
    {
        var same = Guid.NewGuid();
        var oneEmployee = new[]
        {
            new EmployeeDailyCheckIn(same, new DateOnly(2026, 5, 1), Store, 540d),
            new EmployeeDailyCheckIn(same, new DateOnly(2026, 5, 2), Store, 540d),
        };
        var findings = PairCorrelationAnalyzer.FindPairs(oneEmployee,
            minSharedDays: 1, syncMinutes: 5, thresholdPercent: 50);
        Assert.Empty(findings);
    }

    [Fact]
    public async Task Reporting_OverlappingRange_ReturnsOverlapNoticeNotSilentDrop()
    {
        var uc = new ReportingUseCase(new StaticReportLimits(90), new NoopAudit(), new FixedClock(T0), new ScratchFineRepo());
        var hr = new Employee(Guid.NewGuid(), Tenant, Position.CreateSystemRole(SystemRole.HrAdmin),
            new EmployeeName("HR", "Admin"), storeId: Store, hasPin: true);
        var emp = Guid.NewGuid();
        var alreadyExported = Fine.Reconstitute(
            Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(50m), T0.AddDays(-40),
            fineTypeId: null, leaveRequestId: Guid.NewGuid(), issuedBy: null,
            photoEvidenceUrl: null, idempotencyKey: null,
            status: FineStatus.Published, publishedAt: T0.AddDays(-40),
            reviewedBy: hr.Id, reviewDecisionReason: null,
            appealWindowClosesAt: T0.AddDays(-37),
            reversedBy: null, reversedAt: null, reversalReason: null,
            exportedPeriod: "2026-04",
            reviewBatchId: null, hasOpenAppeal: false);

        var selection = await uc.BuildBonusPenaltyAsync(hr,
            new[] { new EmployeeSalesFacts(emp, "Ali", "Store", 1000m, 5) },
            new[] { alreadyExported });

        Assert.Equal(1, selection.AlreadyExportedCount);
        Assert.NotNull(selection.OverlapNoticeAz());
        Assert.Contains("2026-04", selection.AlreadyExportedPeriods);
    }

    [Fact]
    public void JobRunner_DuplicateRegistration_ThrowsSchedulerException()
    {
        var runner = new JobRunnerUseCase(new SingleAcquireRepo(),
            new StaticJobLimits(new JobRunnerSettings(3, 30, 3, 15)),
            new FixedClock(T0), new NoopAudit(), instanceId: "TEST");
        var job = new ScheduledJob("SAME_KEY", (_, _) => Task.FromResult<string?>("x"),
            JobCadence.Daily, JobWeight.Light);
        runner.Register(job);
        var ex = Assert.Throws<DuplicateJobException>(() => runner.Register(job));
        Assert.IsAssignableFrom<SchedulerException>(ex);
    }

    // ═════════════════════════════ TEST DOUBLES ═════════════════════════════ //

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset t, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class ThrowingAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => throw new InvalidOperationException("Audit yazma uğursuz — istisna aşağı buraxılmalıdır.");
    }

    private sealed class ConcurrentAuditRecorder : IAuditLog
    {
        private readonly ConcurrentQueue<string> _actions = new();
        public IReadOnlyCollection<string> Actions => _actions;
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { _actions.Enqueue(action); return Task.CompletedTask; }
    }

    private sealed class AlwaysAllowPerms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SingleReviewerRepo : IEmployeeRepository
    {
        private readonly ConcurrentDictionary<Guid, Employee> _byId = new();
        public Employee Add(SystemRole role)
        {
            var e = new Employee(Guid.NewGuid(), Tenant, Position.CreateSystemRole(role),
                new EmployeeName("T", role.ToString()), storeId: Store, hasPin: true);
            _byId[e.Id] = e;
            return e;
        }
        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(_byId.TryGetValue(employeeId, out var e) ? e : null);
        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default)
            => Task.FromResult<Employee?>(null);
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());
        public Task SaveAsync(Employee employee, CancellationToken ct = default)
        { _byId[employee.Id] = employee; return Task.CompletedTask; }
        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<(string?, int)>((null, 1));
    }

    private sealed class ConcurrentReviewRepo : IPerformanceReviewRepository
    {
        private readonly ConcurrentDictionary<(Guid, Guid, string), PerformanceReview> _byKey = new();
        public IReadOnlyCollection<PerformanceReview> Snapshot() => _byKey.Values.ToList();
        public Task<PerformanceReview?> GetAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default)
            => Task.FromResult(_byKey.TryGetValue((tenantId, employeeId, period), out var r) ? r : null);
        public Task SaveAsync(PerformanceReview review, CancellationToken ct = default)
        { _byKey[(review.TenantId, review.EmployeeId, review.Period)] = review; return Task.CompletedTask; }
        public Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PerformanceReview>>(
                _byKey.Values.Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId).ToList());
    }

    private sealed class StaticKpiCatalog : IKpiCatalogProvider
    {
        private readonly IReadOnlyList<KpiDefinition> _catalog;
        public StaticKpiCatalog(params KpiDefinition[] items) => _catalog = items;
        public Task<IReadOnlyList<KpiDefinition>> GetKpiCatalogAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult(_catalog);
    }

    private sealed class NoopReviewNotifier : IPerformanceReviewNotifier
    {
        public Task NotifyReviewRecordedAsync(Guid t, Guid e, string p, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ConcurrentTicketRepo : ISupportTicketRepository
    {
        private readonly ConcurrentDictionary<(Guid, SupportChannel, Guid), Guid> _open = new();
        private readonly ConcurrentDictionary<Guid, SupportThread> _threads = new();

        public Task<Guid?> FindOpenTicketAsync(Guid tenant, SupportChannel channel, Guid by, CancellationToken ct = default)
            => Task.FromResult(_open.TryGetValue((tenant, channel, by), out var id) ? id : (Guid?)null);
        public Task OpenTicketAsync(Guid ticketId, Guid tenantId, Guid openedBy, string subject,
            SupportChannel channel, bool urgent, DateTimeOffset createdAt,
            Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
        {
            _open.TryAdd((tenantId, channel, openedBy), ticketId);
            _threads[ticketId] = new SupportThread(ticketId, subject, SupportTicketStatus.Open, createdAt,
                new List<SupportMessage>(), channel, OpenedBy: openedBy, IsUrgent: urgent);
            return Task.CompletedTask;
        }
        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default)
            => Task.FromResult(_threads.TryGetValue(ticketId, out var t) ? t : null);
        public Task AppendMessageAsync(TenantScope tenantScope, Guid messageId, Guid ticketId, Guid? senderId, string body,
            bool isFromDeveloper, bool fromTelegram, DateTimeOffset createdAt, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) => Task.CompletedTask;

        // Bu test yarış-şərtlərini ölçür; Telegram izi və filial danışığı onun mövzusu deyil.
        public Task RecordTelegramDeliveryAsync(TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<Guid?> FindOpenBranchTicketAsync(Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default)
            => Task.FromResult<Guid?>(null);
        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AtomicThrottleRepo : ISupportThrottleRepository
    {
        private int _register;
        public int RegisterCount => _register;
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<DateTimeOffset?>(null);
        public Task RegisterMessageAsync(Guid tenantId, Guid employeeId, DateTimeOffset at, CancellationToken ct = default)
        { Interlocked.Increment(ref _register); return Task.CompletedTask; }
    }

    private sealed class SingleAcquireRepo : IScheduledJobRepository
    {
        private int _acquired;
        public int AcquireGrants => _acquired;
        public Task<bool> AcquireAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
            string instanceId, DateTimeOffset now, DateTimeOffset leasedUntil, int maxAttempts, CancellationToken ct = default)
        {
            var previous = Interlocked.CompareExchange(ref _acquired, 1, 0);
            return Task.FromResult(previous == 0);
        }
        public Task<bool> MarkSucceededAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
            string instanceId, DateTimeOffset finishedAt, string? resultDetail, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> MarkFailedAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
            string instanceId, DateTimeOffset finishedAt, string error, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class StaticJobLimits : IJobRunnerLimits
    {
        private readonly JobRunnerSettings _s;
        public StaticJobLimits(JobRunnerSettings s) { _s = s; }
        public Task<JobRunnerSettings> LoadAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_s);
    }

    private sealed class StaticCheckInHistory : ICheckInHistoryReader
    {
        private readonly IReadOnlyList<CheckInObservation> _obs;
        public StaticCheckInHistory(IReadOnlyList<CheckInObservation> obs) => _obs = obs;
        public Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
            Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default)
            => Task.FromResult(_obs);
    }

    private sealed class ConcurrentBaselineRepo : IBehaviorBaselineRepository
    {
        private readonly ConcurrentDictionary<(Guid, Guid), BehaviorBaseline> _byKey = new();
        public int SavedCount => _byKey.Count;
        public Task SaveAsync(BehaviorBaseline baseline, CancellationToken ct = default)
        { _byKey[(baseline.TenantId, baseline.EmployeeId)] = baseline; return Task.CompletedTask; }
        public Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<BehaviorBaseline>>(_byKey.Values.ToList());
    }

    private sealed class StaticBaselineLimits : IBehaviorBaselineLimits
    {
        private readonly int _days;
        public StaticBaselineLimits(int d) { _days = d; }
        public Task<int> GetWindowDaysAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_days);
    }

    private sealed class StaticAuditReader : IAuditLogReader
    {
        private readonly IReadOnlyList<AuditEntry> _entries;
        public StaticAuditReader(IReadOnlyList<AuditEntry> entries) => _entries = entries;
        public Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
            AuditFilter filters, CancellationToken cancellationToken = default)
            => Task.FromResult((_entries, _entries.Count));
        public Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class NoopCorrectionRepo : IExportCorrectionRepository
    {
        public Task SaveAsync(ExportCorrection entry, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
            Guid tenantId, string exportType, DateOnly start, DateOnly end, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ExportCorrection>>(Array.Empty<ExportCorrection>());
    }

    private sealed class UnavailableFace : IFaceControlService
    {
        public bool IsAvailable => false;
        public Task<FaceGateResult> VerifyAsync(Guid userId, FaceGatePoint point, CancellationToken ct = default)
            => throw new InvalidOperationException("Kamera yoxdursa VerifyAsync cagirilmamalidir.");
    }

    private sealed class ReadOnlyProfileReader : IFaceProfileReader
    {
        private readonly IReadOnlyList<FaceProfileSnapshot> _profiles;
        public ReadOnlyProfileReader(params FaceProfileSnapshot[] profiles) => _profiles = profiles;
        public Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(Guid tenantId, CancellationToken cancellationToken = default)
            => Task.FromResult(_profiles);
    }

    private sealed class ThrowIfCalledLicenseRepo : ILicenseTenantRepository
    {
        public int CallCount { get; private set; }
        public Task<LicenseTenantRecord?> GetAsync(Guid tenantId, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult<LicenseTenantRecord?>(null);
        }
    }

    private sealed class ScratchFineRepo : IFineRepository
    {
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopFineBatchQueries : IFineBatchQueries
    {
        public Task<int> UndecidedAppealCountAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class StaticReportLimits : IReportingLimits
    {
        private readonly int _max;
        public StaticReportLimits(int max) { _max = max; }
        public Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_max);
    }
}
