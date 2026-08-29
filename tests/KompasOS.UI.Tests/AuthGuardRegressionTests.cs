using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// Faza 1+2+3 regressiya testləri — auth guard, kiosk lockdown, role-based routing.
/// Bütün testlər <see cref="Sta.Run"/> altında icra olunur çünki
/// <see cref="SnackbarMessageQueue"/> və <see cref="UserControl"/> WPF Dispatcher tələb edir.
/// </summary>
public class AuthGuardRegressionTests
{
    [Fact]
    public void Unauthenticated_ShellViewModel_HasZeroNavItems() => Sta.Run(() =>
    {
        var (shell, actor, _, _) = BuildShell();

        Assert.False(actor.IsAuthenticated);
        Assert.Empty(shell.NavItems);
    });

    [Fact]
    public async Task Login_As_Seller_NavigatesTo_Kiosk_AndLocksSidebar()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role: SystemRole.Seller);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.Equal(SystemRole.Seller, actor.ActorRole);
            Assert.Equal("kiosk", nav.CurrentRoute);
            Assert.True(shell.IsKioskLocked);
            Assert.False(shell.IsSidebarExpanded);
            Assert.Empty(shell.NavItems);
        });
    }

    [Fact]
    public async Task Login_As_Root_NavigatesTo_Admin_AndPopulatesSidebar()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role: SystemRole.Root);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.Equal(SystemRole.Root, actor.ActorRole);
            Assert.Equal("admin", nav.CurrentRoute);
            Assert.False(shell.IsKioskLocked);
            Assert.NotEmpty(shell.NavItems);
        });
    }

    [Fact]
    public void NavigateTo_ProtectedRoute_WhenUnauthenticated_RedirectsToLogin() => Sta.Run(() =>
    {
        var (_, actor, nav, _) = BuildShell();

        Assert.False(actor.IsAuthenticated);
        nav.NavigateTo("admin");

        Assert.Equal("login", nav.CurrentRoute);
    });

    [Fact]
    public async Task SignOut_ClearsNavItems_And_Redirects_ToLogin()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role: SystemRole.Root);

            await login.SubmitCommand.ExecuteAsync(null);
            Assert.NotEmpty(shell.NavItems);

            shell.SignOutCommand.Execute(null);

            Assert.False(actor.IsAuthenticated);
            Assert.Empty(shell.NavItems);
            Assert.Equal("login", nav.CurrentRoute);
        });
    }

    // ------- helpers -------

    private static (ShellViewModel shell, CurrentActorContext actor, NavigationService nav, IServiceProvider sp) BuildShell()
    {
        var services = new ServiceCollection();
        var actor = new CurrentActorContext();
        var snackbar = new SnackbarMessageQueue(TimeSpan.FromSeconds(1));

        services.AddSingleton<ICurrentActorContext>(actor);
        services.AddSingleton(actor);
        services.AddSingleton(snackbar);
        services.AddTransient<StubView>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<ShellViewModel>();

        var sp = services.BuildServiceProvider();
        var nav = sp.GetRequiredService<NavigationService>();
        // Bütün route-lar üçün eyni stub view — CurrentRoute string-i yoxlanılır.
        foreach (var route in new[] { "login", "kiosk", "admin", "recovery" })
            nav.Register(route, typeof(StubView));

        var shell = sp.GetRequiredService<ShellViewModel>();
        return (shell, actor, nav, sp);
    }

    private static LoginViewModel BuildLogin(IServiceProvider sp, CurrentActorContext actor, NavigationService nav, SystemRole role)
    {
        var employeeId = Guid.NewGuid();
        var directory = new FakeDirectory();
        var auth = new AlwaysSucceedAuth();
        var snackbar = sp.GetRequiredService<SnackbarMessageQueue>();
        var vm = new LoginViewModel(directory, auth, nav, actor, NullLogger<LoginViewModel>.Instance, snackbar)
        {
            SelectedEmployee = new EmployeeSummary(employeeId, "Test User", role, Position: null, StoreId: Guid.NewGuid()),
            Pin = "1234"
        };
        return vm;
    }

    private static Task RunStaAsync(Func<Task> body)
    {
        var tcs = new TaskCompletionSource<object?>();
        Sta.Run(() =>
        {
            try
            {
                body().GetAwaiter().GetResult();
                tcs.SetResult(null);
            }
            catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }

    private sealed class StubView : UserControl { }

    private sealed class FakeDirectory : IEmployeeDirectory
    {
        public Task<System.Collections.Generic.IReadOnlyList<EmployeeSummary>> ListActiveAsync(System.Threading.CancellationToken cancellationToken = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<EmployeeSummary>>(Array.Empty<EmployeeSummary>());
    }

    private sealed class AlwaysSucceedAuth : IAuthService
    {
        public Task<AuthAttemptResult> AuthenticateAsync(Guid employeeId, string pin, string? totpCode, System.Threading.CancellationToken cancellationToken = default)
            => Task.FromResult(new AuthAttemptResult(AuthOutcome.Success, employeeId, null));
    }
}
