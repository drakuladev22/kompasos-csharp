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
    public async Task Login_As_Seller_NavigatesTo_MyDay_And_Never_To_Admin()
    {
        // TƏHLÜKƏSİZLİK REQRESSİYASI (qalır): bir vaxtlar bu test Seller üçün `"admin"`
        // route-unu GÖZLƏYİRDİ və beləliklə bir bug-ı sabitləşdirirdi — satıcı DB
        // sağlamlığını, işçi sayını və icazə statistikasını görürdü.
        //
        // 2026-09-21 — İKİNCİ DƏYİŞİKLİK (sahibin qərarı: «kiosk məntiqini proqramla
        // birləşdirək»): satıcı ARTIQ kiosk qabığına kilidlənmir. Kiosk funksiyaları adi
        // proqramın «Mənim günüm» bölməsinə köçdü; bölmələri isə onsuz da İCAZƏLƏR süzür.
        // Kilid yalnız `--kiosk` ilə açılmış ortaq terminal maşınında mənalıdır.
        //
        // DƏYİŞMƏYƏN zəmanət: satıcı HEÇ VAXT idarəetmə panelinə düşmür.
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role: SystemRole.Seller);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.Equal(SystemRole.Seller, actor.ActorRole);
            Assert.Equal("my-day", nav.CurrentRoute);
            Assert.NotEqual("admin", nav.CurrentRoute);

            // Shell artıq gizlədilmir — satıcı öz bölmələrini görməlidir.
            Assert.True(shell.IsShellVisible);
        });
    }

    /// <summary>
    /// K-13: kamera operatoru artiq «kiosk»-a YOX, oz IS YERINE yonlendirilir.
    ///
    /// <para>
    /// Bu test evvel `Assert.Equal("kiosk", ...)` yazirdi ve SEHV davranisi kilidleyirdi:
    /// `can_verify_returns` flag-inin YEGANE sahibi kiosk ekranina dusurdu, yan menyu ise
    /// rol blokuna gore gizlenirdi -- yeni «Qayidis Tesdiqi» ekrani HEC BIR yolla acila
    /// bilmirdi ve 3 addimli icaze axini hec vaxt tamamlanmirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Login_As_CameraOperator_NavigatesTo_Their_Work_Screen()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role: SystemRole.CameraOperator);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.Equal("leave-verification", nav.CurrentRoute);
            // Menyu da gorunmelidir -- eks halda operator basqa hec neye keçe bilmez.
            Assert.True(shell.IsShellVisible);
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
            Assert.True(shell.IsShellVisible);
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
        foreach (var route in new[]
                 { "login", "kiosk", "admin", "recovery", "leave-verification", "my-day", "daily-attendance" })
            nav.Register(route, typeof(StubView));

        var shell = sp.GetRequiredService<ShellViewModel>();
        return (shell, actor, nav, sp);
    }

    private static LoginViewModel BuildLogin(IServiceProvider sp, CurrentActorContext actor, NavigationService nav, SystemRole role)
    {
        var employeeId = Guid.NewGuid();
        var auth = new AlwaysSucceedPasswordAuth(employeeId, role);
        var snackbar = sp.GetRequiredService<SnackbarMessageQueue>();
        var vm = new LoginViewModel(auth, nav, actor, NullLogger<LoginViewModel>.Instance, NoOverridePermissions.Instance, snackbar)
        {
            Username = "testuser",
            Password = "test-password",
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

    private sealed class AlwaysSucceedPasswordAuth : IPasswordAuthenticator
    {
        private readonly Guid _empId;
        private readonly SystemRole _role;
        public AlwaysSucceedPasswordAuth(Guid empId, SystemRole role) { _empId = empId; _role = role; }
        public Task<PasswordLoginResult> LoginAsync(string username, string password, System.Threading.CancellationToken cancellationToken = default)
            => Task.FromResult(new PasswordLoginResult(
                PasswordLoginOutcome.Success,
                EmployeeId: _empId,
                TenantId: Guid.NewGuid(),
                StoreId: Guid.NewGuid(),
                Role: _role,
                FullName: "Test User",
                Username: username));

        public Task<PasswordChangeResult> ChangeOwnPasswordAsync(
            string username, string currentPassword, string newPassword,
            System.Threading.CancellationToken cancellationToken = default)
            => Task.FromResult(new PasswordChangeResult(PasswordChangeOutcome.Success));
    }
}
