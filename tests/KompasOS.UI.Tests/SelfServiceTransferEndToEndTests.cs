using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Kiosk;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Köçürmə istə» — ekran əmrindən anbara qədər REAL zəncir: <see cref="EmployeeHomeViewModel"/>
/// → <see cref="EmployeeSelfServiceActions"/> → <see cref="EmployeeTransferUseCase"/>.
///
/// <para>
/// <b>Niyə ayrıca test:</b> mövcud testlər ekranı SAXTA əməliyyat körpüsü ilə, use-case-i isə
/// ekransız sınayırdı — yəni «düyməni basdım, sorğu yarandımı» sualına heç biri cavab
/// vermirdi (sahibin şikayəti, 2026-09-26: «köçürmə sorğusu işləmir»).
/// </para>
/// </summary>
public class SelfServiceTransferEndToEndTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000a1");
    private static readonly Guid StoreA = Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000a1");
    private static readonly Guid StoreB = Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000a2");
    private static readonly Guid Employee = Guid.Parse("cccccccc-0000-0000-0000-0000000000a1");

    [Fact]
    public async Task Pressing_the_button_creates_a_pending_request_to_the_chosen_store()
    {
        var f = new Fixture();

        await f.Vm.RequestTransferCommand.ExecuteAsync(null);

        var request = Assert.Single(f.Repo.All.Values);
        Assert.Equal(Employee, request.EmployeeId);
        Assert.Equal(Employee, request.RequestedBy);
        Assert.Equal(StoreA, request.FromStoreId);
        Assert.Equal(StoreB, request.ToStoreId);
        Assert.Equal(TransferStatus.PendingApproval, request.Status);
        Assert.Contains("göndərildi", f.Vm.ActionStatus, StringComparison.Ordinal);
    }

    /// <summary>
    /// Öz filialı hədəf siyahısında OLMAMALIDIR — «öz filialına köçürmə» mənasızdır və DB
    /// CHECK-i (<c>chk_transfer_different_store</c>) onu onsuz da rədd edərdi.
    /// </summary>
    [Fact]
    public async Task The_own_store_is_not_offered_as_a_destination()
    {
        var f = new Fixture();

        await f.Vm.RequestTransferCommand.ExecuteAsync(null);

        Assert.Equal(new[] { StoreB }, f.OfferedStores);
    }

    /// <summary>
    /// Filial seçimində «Ləğv» — heç nə yazılmır və səbəb dialoqu AÇILMIR.
    /// Əvvəl ləğv boş filial ID-si (<see cref="Guid.Empty"/>) kimi qayıdırdı və axın
    /// səbəb soruşub mövcud olmayan filiala sorğu göndərməyə çalışırdı.
    /// </summary>
    [Fact]
    public async Task Cancelling_the_store_choice_writes_nothing()
    {
        var f = new Fixture { ChosenStore = null };

        await f.Vm.RequestTransferCommand.ExecuteAsync(null);

        Assert.Empty(f.Repo.All);
        Assert.Equal(0, f.ReasonPrompts);
    }

    // ═════════════════════════ QOŞQU ═════════════════════════

    private sealed class Fixture
    {
        public Fixture()
        {
            var clock = new FixedClock();
            var transfers = new EmployeeTransferUseCase(
                Repo, clock, new NoopDispatcher(), new NoopAudit(), new AllowAllPermissions(), new UnusedEmployees());

            var actions = new EmployeeSelfServiceActions(
                annualLeave: null!, openShifts: null!, tasks: null!,
                transfers, new TwoStores(), points: null!, clock, handoffs: null!,
                NullLogger<EmployeeSelfServiceActions>.Instance);

#pragma warning disable CS0618 // test scope-u
            Vm = new EmployeeHomeViewModel
            {
                Context = new KioskHomeContext(TenantScope.ForTests(Tenant), Employee, StoreA),
                Actions = actions,
                ChoicePrompt = (_, _, options) =>
                {
                    OfferedStores = options.Select(o => o.Id).ToList();
                    return ChosenStore;
                },
                TextPrompt = (_, _, _) => { ReasonPrompts++; return "Evə daha yaxın filialda işləmək istəyirəm"; },
            };
#pragma warning restore CS0618
        }

        public Guid? ChosenStore { get; set; } = StoreB;
        public IReadOnlyList<Guid> OfferedStores { get; private set; } = Array.Empty<Guid>();
        public int ReasonPrompts { get; private set; }
        public InMemoryTransfers Repo { get; } = new();
        public EmployeeHomeViewModel Vm { get; }
    }

    internal sealed class InMemoryTransfers : IEmployeeTransferRepository
    {
        public ConcurrentDictionary<Guid, EmployeeTransferRequest> All { get; } = new();

        public Task<EmployeeTransferRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(requestId, out var r) ? r : null);
        public Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(All.Values.FirstOrDefault(r =>
                r.TenantId == tenantId && r.EmployeeId == employeeId && r.Status == TransferStatus.PendingApproval));
        public Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default)
        { All[request.Id] = request; return Task.CompletedTask; }
    }

    private sealed class TwoStores : IBenchmarkMetricProvider
    {
#pragma warning disable CS0618 // saxta adapter köhnə imzanı realizə edir
        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>
            {
                [StoreA] = "A filialı",
                [StoreB] = "B filialı",
            });

        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
            Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, double>>(new Dictionary<Guid, double>());
#pragma warning restore CS0618
    }

    private sealed class UnusedEmployees : IEmployeeRepository
    {
        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(Employee employee, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 9, 26, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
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
