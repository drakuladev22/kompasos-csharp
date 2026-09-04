using System;
using System.Collections.Generic;
using System.Threading;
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
/// K-14 — login-dən sonra FƏRDİ icazə override-larının yüklənməsi.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> <c>ICurrentActorContext.SetOverrides</c> produksiyada
/// HEÇ VAXT çağırılmırdı (yalnız testlərdə). Nəticədə menyu və route qapıları YALNIZ
/// rol-defoltuna baxırdı: bir istifadəçidən açıq şəkildə GERİ ALINMIŞ bölmə ona görünməyə
/// davam edirdi. Bu, «görmək = səlahiyyət» qaydasının birbaşa pozuntusudur (CLAUDE.md).
/// </para>
/// </summary>
public class LoginOverrideLoadingTests
{
    /// <summary>Fərdi <c>DENY</c> menyudan bölməni ÇIXARMALIDIR.</summary>
    [Fact]
    public async Task A_denied_permission_is_applied_after_login()
    {
        await RunStaAsync(async () =>
        {
            var permissions = new StubPermissions(
                granted: new HashSet<Permission>(),
                denied: new HashSet<Permission> { Permission.CanExportReports });

            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, SystemRole.HrAdmin, permissions);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.False(actor.HasPermission(Permission.CanExportReports));
            Assert.DoesNotContain(shell.NavItems, i => i.Route == "monthly-reports");
        });
    }

    /// <summary>Fərdi <c>GRANT</c> rol-defoltunda olmayan bölməni AÇMALIDIR.</summary>
    [Fact]
    public async Task A_granted_permission_is_applied_after_login()
    {
        await RunStaAsync(async () =>
        {
            var permissions = new StubPermissions(
                granted: new HashSet<Permission> { Permission.CanViewAuditLogs },
                denied: new HashSet<Permission>());

            var (shell, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, SystemRole.StoreManager, permissions);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.HasPermission(Permission.CanViewAuditLogs));
        });
    }

    /// <summary>
    /// <b>FAIL-CLOSED:</b> override oxusu alınmasa sessiya AÇILMAMALIDIR. Sükutla davam
    /// etmək istifadəçiyə məhz ondan geri alınmış bölmələri göstərərdi.
    /// </summary>
    [Fact]
    public async Task Login_is_refused_when_overrides_cannot_be_read()
    {
        await RunStaAsync(async () =>
        {
            var (_, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, SystemRole.HrAdmin, new ThrowingPermissions());

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.False(actor.IsAuthenticated);
            Assert.NotEqual("admin", nav.CurrentRoute);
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
        foreach (var route in new[] { "login", "kiosk", "admin", "recovery", "leave-verification" })
            nav.Register(route, typeof(StubView));

        return (sp.GetRequiredService<ShellViewModel>(), actor, nav, sp);
    }

    private static LoginViewModel BuildLogin(
        IServiceProvider sp, CurrentActorContext actor, NavigationService nav,
        SystemRole role, IPermissionService permissions)
    {
        var auth = new StubPasswordAuth(Guid.NewGuid(), role);
        return new LoginViewModel(
            auth, nav, actor, NullLogger<LoginViewModel>.Instance, permissions,
            sp.GetRequiredService<SnackbarMessageQueue>())
        {
            Username = "testuser",
            Password = "test-password",
        };
    }

    /// <summary>
    /// Layihənin mövcud <see cref="Sta"/> köməkçisindən istifadə edir — o, təkcə STA
    /// thread-i deyil, WPF <c>Dispatcher</c>-ini də qurur. Xam <c>Thread</c> kifayət
    /// etmirdi: <c>SnackbarMessageQueue</c> konstruktoru dispatcher tələb edir.
    /// </summary>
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

    private sealed class StubPermissions : IPermissionService
    {
        private readonly PermissionOverrideSet _set;
        public StubPermissions(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied)
            => _set = new PermissionOverrideSet(granted, denied);

        public Task<PermissionOverrideSet> ListOverridesAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => Task.FromResult(_set);
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ThrowingPermissions : IPermissionService
    {
        public Task<PermissionOverrideSet> ListOverridesAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => throw new InvalidOperationException("Postgres bağlantısı yoxdur.");
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubPasswordAuth : IPasswordAuthenticator
    {
        private readonly Guid _id;
        private readonly SystemRole _role;
        public StubPasswordAuth(Guid id, SystemRole role) { _id = id; _role = role; }

        public Task<PasswordLoginResult> LoginAsync(string username, string password, CancellationToken ct = default)
            => Task.FromResult(new PasswordLoginResult(
                PasswordLoginOutcome.Success,
                EmployeeId: _id,
                TenantId: Guid.NewGuid(),
                // Mağazaya bağlı rollar üçün `store_id` NULL ola bilməz — login onu
                // fail-closed rədd edir (mövcud qoruma).
                StoreId: Guid.NewGuid(),
                Role: _role,
                Username: username));

        /// <summary>Bu testlərdə şifrə dəyişikliyi axını işlədilmir.</summary>
        public Task<PasswordChangeResult> ChangeOwnPasswordAsync(
            string username, string currentPassword, string newPassword, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
