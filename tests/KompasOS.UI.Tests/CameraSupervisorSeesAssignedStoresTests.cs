using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// Kamera nəzarətçisinin filial əhatəsi girişdə TƏYİNAT dəstindən qurulur (canlı QA, 2026-09-28).
///
/// <para>
/// <b>Nə sınmışdı:</b> nəzarətçi <c>SingleStore(öz filialı)</c> alırdı. CEO QA Kamera-ya ikinci
/// filial verdi, ekran «2 filiala baxır» dedi, həmin filialın satıcısının gecikmiş qayıdışı isə
/// növbəyə DÜŞMƏDİ — o filialda qayıdışı təsdiqləyən yox idi.
/// </para>
/// </summary>
public class CameraSupervisorSeesAssignedStoresTests
{
    private static readonly Guid Tenant = Guid.Parse("e3209df2-7ca9-4be2-aea0-fabde4459474");
    private static readonly Guid Home = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Second = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Operator = Guid.Parse("cccccccc-0000-0000-0000-000000000003");

    [Fact]
    public async Task The_supervisor_covers_every_assigned_store() => await RunStaAsync(async () =>
    {
        var camera = CameraEmployee();
        camera.AssignStore(Home);
        camera.AssignStore(Second);

        var actor = await LoginAsync(new Repo(camera));

        Assert.True(actor.CurrentStoreScope.CoversStore(Home));
        Assert.True(actor.CurrentStoreScope.CoversStore(Second));
    });

    [Fact]
    public async Task Without_assignments_only_the_home_store_is_covered_never_all() => await RunStaAsync(async () =>
    {
        var actor = await LoginAsync(new Repo(CameraEmployee()));

        Assert.Equal(StoreScopeCategory.SingleStore, actor.CurrentStoreScope.Category);
        Assert.True(actor.CurrentStoreScope.CoversStore(Home));
        Assert.False(actor.CurrentStoreScope.CoversStore(Second));
    });

    [Fact]
    public async Task An_unreadable_assignment_falls_back_to_the_home_store() => await RunStaAsync(async () =>
    {
        var actor = await LoginAsync(new Repo(null, throws: true));

        Assert.True(actor.IsAuthenticated);
        Assert.Equal(StoreScopeCategory.SingleStore, actor.CurrentStoreScope.Category);
        Assert.True(actor.CurrentStoreScope.CoversStore(Home));
    });

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private static async Task<CurrentActorContext> LoginAsync(IEmployeeRepository employees)
    {
        var services = new ServiceCollection();
        var actor = new CurrentActorContext();
        services.AddSingleton<ICurrentActorContext>(actor);
        services.AddSingleton(actor);
        services.AddSingleton(new SnackbarMessageQueue(TimeSpan.FromSeconds(1)));
        services.AddTransient<StubView>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        var sp = services.BuildServiceProvider();
        var nav = sp.GetRequiredService<NavigationService>();
        foreach (var route in new[] { "login", "admin", "recovery", "leave-verification", "my-day" })
            nav.Register(route, typeof(StubView));

        var login = new LoginViewModel(
            new StubPasswordAuth(), nav, actor, NullLogger<LoginViewModel>.Instance, new NoOverrides(),
            sp.GetRequiredService<SnackbarMessageQueue>(), employees: employees)
        {
            Username = "qa.kamera",
            Password = "test-password",
        };
        await login.SubmitCommand.ExecuteAsync(null);
        return actor;
    }

    private static Employee CameraEmployee() =>
        new(Operator, Tenant, Position.CreateSystemRole(SystemRole.CameraOperator),
            new EmployeeName("QA", "Kamera"), storeId: Home, hasPin: true);

    private static Task RunStaAsync(Func<Task> body)
    {
        var tcs = new TaskCompletionSource<object?>();
        Sta.Run(() =>
        {
            try { body().GetAwaiter().GetResult(); tcs.SetResult(null); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    private sealed class StubView : UserControl { }

    private sealed class StubPasswordAuth : IPasswordAuthenticator
    {
        public Task<PasswordLoginResult> LoginAsync(string username, string password, CancellationToken ct = default)
            => Task.FromResult(new PasswordLoginResult(
                PasswordLoginOutcome.Success, EmployeeId: Operator, TenantId: Tenant,
                StoreId: Home, Role: SystemRole.CameraOperator, Username: username));

        public Task<PasswordChangeResult> ChangeOwnPasswordAsync(
            string username, string currentPassword, string newPassword, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class NoOverrides : IPermissionService
    {
        public Task<PermissionOverrideSet> ListOverridesAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => Task.FromResult(new PermissionOverrideSet(new HashSet<Permission>(), new HashSet<Permission>()));
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Repo : IEmployeeRepository
    {
        private readonly Employee? _employee;
        private readonly bool _throws;
        public Repo(Employee? employee, bool throws = false) { _employee = employee; _throws = throws; }

        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => _throws ? throw new InvalidOperationException("baza əlçatmazdır") : Task.FromResult(_employee);
        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default)
            => Task.FromResult<Employee?>(null);
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());
        public Task SaveAsync(Employee employee, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<(string?, int)>((null, 1));
    }
}
