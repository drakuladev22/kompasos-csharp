using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Dashboards;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class DashboardLayoutUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public void SplitEntry_Parses_Encoded_Placement()
    {
        var (key, placement) = DashboardLayoutCatalog.SplitEntry("stat_tiles@0,0,2");
        Assert.Equal("stat_tiles", key);
        Assert.Equal((0, 0, 2), placement);
    }

    [Fact]
    public void SplitEntry_Bare_Key_Has_Null_Placement()
    {
        var (key, placement) = DashboardLayoutCatalog.SplitEntry("fines_chart");
        Assert.Equal("fines_chart", key);
        Assert.Null(placement);
    }

    [Fact]
    public void SplitEntry_Malformed_Returns_Null_Placement_Not_Exception()
    {
        var (_, placement) = DashboardLayoutCatalog.SplitEntry("stat_tiles@abc,xyz");
        Assert.Null(placement);
    }

    [Fact]
    public void Normalize_Resolves_Overlap_Without_Losing_Widgets()
    {
        var entries = new[]
        {
            ("a", (0, 0, 2) as (int, int, int)?),
            ("b", (0, 0, 2) as (int, int, int)?),   // eyni xanaya düşür
            ("c", (0, 2, 1) as (int, int, int)?),
        };
        var placements = DashboardLayoutCatalog.Normalize(entries, columns: 3);
        Assert.Equal(3, placements.Count);
        // Bütün xanalar unikaldır.
        var allCells = placements.SelectMany(p => p.Cells()).ToList();
        Assert.Equal(allCells.Count, allCells.Distinct().Count());
    }

    [Fact]
    public async Task Save_Rejected_Without_Edit_Permission()
    {
        var employees = new Repo();
        var seller = employees.Add(SystemRole.Seller);
        var uc = MakeUc(employees);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.SaveAsync(Tenant, seller.Id, new[] { "stat_tiles" }));
    }

    [Fact]
    public async Task Save_Silently_Drops_Foreign_Keys()
    {
        var employees = new Repo();
        var root = employees.Add(SystemRole.Root);
        var store = new FakeStore();
        var uc = MakeUc(employees, store);

        var view = await uc.SaveAsync(Tenant, root.Id, new[] { "stat_tiles", "invented", "fines_chart" });

        Assert.DoesNotContain("invented", view.Visible);
        Assert.Contains("stat_tiles", view.Visible);
    }

    [Fact]
    public async Task Reset_Writes_Default_Layout_Not_Null()
    {
        var employees = new Repo();
        var root = employees.Add(SystemRole.Root);
        var store = new FakeStore();
        var uc = MakeUc(employees, store);

        var view = await uc.ResetAsync(Tenant, root.Id);

        Assert.True(view.IsDefault);
        Assert.NotNull(store.Last);
        Assert.NotEmpty(store.Last!);   // sətir yazılır, null yaradılmır
    }

    [Fact]
    public async Task Stored_Empty_Array_Means_All_Hidden_Not_Default()
    {
        var employees = new Repo();
        var root = employees.Add(SystemRole.Root);
        var store = new FakeStore { Preload = Array.Empty<string>() };
        var uc = MakeUc(employees, store);

        var view = await uc.ViewForAsync(Tenant, root.Id);

        Assert.False(view.IsDefault);
        Assert.Empty(view.Visible);   // istifadəçi hər şeyi qəsdən gizlədib
    }

    // ─────────────── köməkçilər ───────────────
    private static DashboardLayoutUseCase MakeUc(Repo employees, FakeStore? store = null)
    {
        return new DashboardLayoutUseCase(
            employees, store ?? new FakeStore(),
            new StaticCatalog(new[]
            {
                new DashboardWidget("stat_tiles", "Kartlar", "..."),
                new DashboardWidget("fines_chart", "Cərimə qrafiki", "...",
                    RequiredFlag: PermissionCatalog.DbKey(Permission.CanViewEmployeeReports)),
                new DashboardWidget("workload_fairness", "İş yükü", "..."),
            }),
            new StaticLimits(columns: 3));
    }

    private sealed class Repo : IEmployeeRepository
    {
        private readonly ConcurrentDictionary<Guid, Employee> _byId = new();
        public Employee Add(SystemRole role)
        {
            var e = new Employee(Guid.NewGuid(), Tenant, Position.CreateSystemRole(role),
                new EmployeeName("T", role.ToString()), storeId: Guid.NewGuid(), hasPin: true);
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

    private sealed class FakeStore : IDashboardLayoutStore
    {
        public IReadOnlyList<string>? Preload { get; set; }
        public IReadOnlyList<string>? Last { get; private set; }
        public Task<IReadOnlyList<string>?> LoadAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(Last ?? Preload);
        public Task SaveAsync(Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default)
        { Last = layout; return Task.CompletedTask; }
    }

    private sealed class StaticCatalog : IDashboardCatalogProvider
    {
        private readonly IReadOnlyList<DashboardWidget> _list;
        public StaticCatalog(IReadOnlyList<DashboardWidget> list) { _list = list; }
        public Task<IReadOnlyList<DashboardWidget>> GetCatalogAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult(_list);
    }

    private sealed class StaticLimits : IDashboardLayoutLimits
    {
        private readonly int _c;
        public StaticLimits(int columns) { _c = columns; }
        public Task<int> GetGridColumnsAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_c);
    }
}
