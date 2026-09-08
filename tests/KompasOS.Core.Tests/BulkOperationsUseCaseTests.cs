using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// <see cref="BulkOperationsUseCase"/> invariantları: hər sətir öz RoleGuard-ından keçir,
/// qismən icra (bir sətrin rəddi qalanları dayandırmır), self-escalation/hierarchy qorumaları.
/// </summary>
public class BulkOperationsUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Mixed_Batch_Partial_Success_Continues_Past_Failure()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var sellerA = repo.Add(SystemRole.Seller);
        var sellerB = repo.Add(SystemRole.Seller);
        var peerHrAdmin = repo.Add(SystemRole.HrAdmin); // eyni pillə — hierarchy rədd edəcək
        var newStoreId = Guid.NewGuid();

        var uc = MakeUc(repo);
        var items = new[]
        {
            new BulkOperationItem(sellerA.Id, BulkOperationType.Transfer, NewStoreId: newStoreId),
            new BulkOperationItem(peerHrAdmin.Id, BulkOperationType.Transfer, NewStoreId: newStoreId),
            new BulkOperationItem(sellerB.Id, BulkOperationType.Transfer, NewStoreId: newStoreId),
        };

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, items);

        Assert.Equal(3, result.TotalCount);
        Assert.Equal(2, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal(peerHrAdmin.Id, result.Failures.Single().EmployeeId);
        Assert.Equal(newStoreId, sellerA.StoreId);
        Assert.Equal(newStoreId, sellerB.StoreId);
        Assert.NotEqual(newStoreId, peerHrAdmin.StoreId);
    }

    [Fact]
    public async Task Self_Escalation_Blocked()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var uc = MakeUc(repo);

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(hrAdmin.Id, BulkOperationType.Transfer, NewStoreId: Guid.NewGuid()),
        });

        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
    }

    [Fact]
    public async Task Employee_Not_Found_Recorded_As_Failure_Not_Exception()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var uc = MakeUc(repo);

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(Guid.NewGuid(), BulkOperationType.Transfer, NewStoreId: Guid.NewGuid()),
        });

        Assert.Equal(1, result.FailureCount);
        Assert.Contains("tapılmadı", result.Failures.Single().Reason);
    }

    [Fact]
    public async Task RoleChange_Succeeds_And_Audits_Removed_Overrides()
    {
        var repo = new Repo();
        var root = repo.Add(SystemRole.Root);
        var seller = repo.Add(SystemRole.Seller);
        seller.ApplyOverride(new PermissionOverride(Permission.CanIssueFines, PermissionEffect.Grant, root.Id));

        var audit = new CapturingAudit();
        var uc = MakeUc(repo, audit: audit);
        var newPosition = Position.CreateSystemRole(SystemRole.StoreManager);

        var result = await uc.ExecuteAsync(Tenant, root.Id, new[]
        {
            new BulkOperationItem(seller.Id, BulkOperationType.RoleChange, NewPosition: newPosition),
        });

        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(SystemRole.StoreManager, seller.Position.EffectiveSystemRole);
        Assert.Contains(audit.Actions, a => a.StartsWith($"bulk.rolechange.overrides_removed:{seller.Id}:"));
    }

    [Fact]
    public async Task RoleChange_Denied_When_New_Role_Outranks_Actor()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var seller = repo.Add(SystemRole.Seller);
        var uc = MakeUc(repo);
        var newPosition = Position.CreateSystemRole(SystemRole.Ceo); // HrAdmin > Ceo yüksəklikdə deyil

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(seller.Id, BulkOperationType.RoleChange, NewPosition: newPosition),
        });

        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal(SystemRole.Seller, seller.Position.EffectiveSystemRole);
    }

    [Fact]
    public async Task SalaryChange_Calls_Compensation_Store()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var seller = repo.Add(SystemRole.Seller);
        var compensation = new CompensationStore();
        var uc = MakeUc(repo, compensation);
        var newSalary = new Money(1500m);

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(seller.Id, BulkOperationType.SalaryChange, NewSalary: newSalary),
        });

        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(newSalary, compensation.Updates[seller.Id]);
    }

    [Fact]
    public async Task Missing_Required_Field_Recorded_As_Failure()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var seller = repo.Add(SystemRole.Seller);
        var uc = MakeUc(repo);

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(seller.Id, BulkOperationType.Transfer, NewStoreId: null),
        });

        Assert.Equal(1, result.FailureCount);
    }

    [Fact]
    public async Task Untrusted_Clock_Fails_Entire_Batch_Without_Mutating()
    {
        var repo = new Repo();
        var hrAdmin = repo.Add(SystemRole.HrAdmin);
        var seller = repo.Add(SystemRole.Seller);
        var originalStore = seller.StoreId;
        var uc = MakeUc(repo, trust: TimeTrustLevel.Untrusted);

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(seller.Id, BulkOperationType.Transfer, NewStoreId: Guid.NewGuid()),
        });

        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal(originalStore, seller.StoreId);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    // ─────────────── SEC-008 tenant izolyasiyası ───────────────
    // Bu iki test əvvəl `TenantIsolationRegressionTests`-də BOŞ GÖVDƏLİ «Skip» marker idi
    // («Batch B refactor: BulkOperationsUseCase TenantScope alanda aktivləşir»). Refaktor
    // FAKTİKİ olaraq edilib — UC `tenantId` alır və hər reyestr çağırışına ötürür — sadəcə
    // testlər yazılmamışdı, yəni zəmanət SÜBUTSUZ qalmışdı.

    [Fact]
    public async Task Cross_Tenant_Actor_Rejected_Before_Any_Mutation()
    {
        var repo = new Repo();
        var otherTenant = new Guid("22222222-2222-2222-2222-222222222222");
        // Aktor B şirkətindədir; sorğu isə A şirkətinin adından gəlir.
        var foreignActor = repo.Add(SystemRole.HrAdmin, otherTenant);
        var victim = repo.Add(SystemRole.Seller);   // A şirkətinin işçisi
        var originalStore = victim.StoreId;

        var compensation = new CompensationStore();
        var uc = MakeUc(repo, compensation);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.ExecuteAsync(
            Tenant, foreignActor.Id, new[]
            {
                new BulkOperationItem(victim.Id, BulkOperationType.Transfer, NewStoreId: Guid.NewGuid()),
            }));

        // Sətir toxunulmamış qalmalıdır — aktor tapılmadıqda döngəyə ümumiyyətlə girilmir.
        Assert.Equal(originalStore, victim.StoreId);
        Assert.Empty(compensation.Updates);
    }

    [Fact]
    public async Task Cross_Tenant_Target_Is_Failure_Row_Not_Mutation()
    {
        var repo = new Repo();
        var otherTenant = new Guid("22222222-2222-2222-2222-222222222222");
        var hrAdmin = repo.Add(SystemRole.HrAdmin);                 // A şirkəti
        var foreignTarget = repo.Add(SystemRole.Seller, otherTenant); // B şirkəti
        var originalStore = foreignTarget.StoreId;

        var uc = MakeUc(repo);

        var result = await uc.ExecuteAsync(Tenant, hrAdmin.Id, new[]
        {
            new BulkOperationItem(foreignTarget.Id, BulkOperationType.Transfer, NewStoreId: Guid.NewGuid()),
        });

        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Contains("tapılmadı", result.Failures.Single().Reason);
        Assert.Equal(originalStore, foreignTarget.StoreId);
    }

    private static BulkOperationsUseCase MakeUc(
        Repo repo, CompensationStore? compensation = null,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified, CapturingAudit? audit = null)
    {
        return new BulkOperationsUseCase(
            repo, compensation ?? new CompensationStore(),
            new StaticClock(T0, trust), new NoopDispatcher(), audit ?? new CapturingAudit(),
            AlwaysAllowPermissions.Instance);
    }

    /// <summary>
    /// TENANT-AWARE saxta reyestr. Açar <c>(tenantId, employeeId)</c>-dir — məhz real
    /// <c>SupabaseEmployeeRepository</c>-dəki <c>WHERE tenant_id = @t AND id = @id</c> kimi.
    /// <para>
    /// Əvvəl açar yalnız <c>employeeId</c> idi, yəni saxta reyestr tenant parametrini SÜKUTLA
    /// atırdı — bu quruluşda cross-tenant test yazmaq mümkün deyildi (istənilən tenant ilə
    /// hər işçi tapılırdı). Bu, tenant izolyasiyası testlərinin illər boyu «Skip» qalmasının
    /// texniki səbəbi idi.
    /// </para>
    /// </summary>
    private sealed class Repo : IEmployeeRepository
    {
        private readonly ConcurrentDictionary<(Guid Tenant, Guid Id), Employee> _byId = new();

        public Employee Add(SystemRole role, Guid? tenantId = null)
        {
            var employee = new Employee(
                Guid.NewGuid(), tenantId ?? Tenant, Position.CreateSystemRole(role),
                new EmployeeName("Test", role.ToString()), storeId: Guid.NewGuid(), hasPin: true);
            _byId[(employee.TenantId, employee.Id)] = employee;
            return employee;
        }

        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(_byId.TryGetValue((tenantId, employeeId), out var e) ? e : null);

        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default) =>
            Task.FromResult<Employee?>(_byId
                .Where(kv => kv.Key.Tenant == tenantId)
                .Select(kv => kv.Value)
                .FirstOrDefault(e => e.Username == username));

        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());

        public Task SaveAsync(Employee employee, CancellationToken ct = default)
        {
            _byId[(employee.TenantId, employee.Id)] = employee;
            return Task.CompletedTask;
        }

        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<(string?, int)>((null, 1));
    }

    private sealed class CompensationStore : IEmployeeCompensationStore
    {
        public Dictionary<Guid, Money> Updates { get; } = new();

        public Task UpdateMonthlyAsync(Guid employeeId, Money newSalary, CancellationToken ct = default)
        {
            Updates[employeeId] = newSalary;
            return Task.CompletedTask;
        }
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class CapturingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }
}
