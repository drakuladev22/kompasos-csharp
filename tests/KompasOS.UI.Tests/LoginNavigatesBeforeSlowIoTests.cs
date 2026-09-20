using System;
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
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// EKRAN KEÇİDİ YAVAŞ I/O-DAN ƏVVƏLDİR.
///
/// <para>
/// <b>Nə sınmışdı (istifadəçinin gördüyü):</b> giriş edilir, sağda panellər açılır,
/// mərkəzdə isə HƏLƏ DƏ giriş formu qalır; bir müddət sonra əsas ekran gəlir.
/// </para>
///
/// <para>
/// <b>Kök səbəb naviqasiyada DEYİL, SIRADA idi.</b> <c>SetAuthenticatedActor</c>
/// <c>AuthChanged</c> atəşləyir və shell DƏRHAL açılır. Ondan sonra SEC-011 sessiyası
/// bazaya yazılırdı (<c>await</c>), <c>RouteAfterLogin</c> isə YALNIZ o bitəndən sonra
/// işləyirdi. Canlı jurnalda «Login uğurlu» ilə növbəti sətir arasında <b>28 saniyə</b>
/// ölçüldü — bütün həmin müddət ərzində panellər açıq, mərkəz login formu.
/// </para>
/// <para>
/// Məhz buna görə əvvəlki «login marşrutunu blokla» düzəlişi simptoma TOXUNMADI: heç kim
/// login marşrutuna keçmirdi, sadəcə ondan çıxış gecikirdi. Eyni gecikmə «əsas ekran gec
/// açılır» şikayətinin də özüdür.
/// </para>
///
/// <para>
/// Test bunu ICRA ilə sabitləyir: sessiya qoşqusu BLOKLANIR, naviqasiyanın isə artıq baş
/// tutduğu yoxlanılır. Sıra geri qayıtsa test ASILIB QALMAZ — `Assert` dərhal sınar.
/// </para>
/// </summary>
public class LoginNavigatesBeforeSlowIoTests
{
    [Fact]
    public async Task Sessiya_yazısı_gözlənilərkən_ekran_ARTIQ_dəyişib()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = Build();
            var sessions = new BlockingSessions();
            var login = MakeLogin(sp, actor, nav, SystemRole.Ceo, sessions);

            var submit = login.SubmitCommand.ExecuteAsync(null);

            // Sessiya yazısı BAŞLAYIB və hələ bitməyib.
            Assert.True(await sessions.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)));

            // MƏHZ BU ANDA ekran düzgün olmalıdır — istifadəçinin gözlədiyi yer buradır.
            Assert.Equal("admin", nav.CurrentRoute);
            Assert.IsNotType<LoginStubView>(shell.CurrentView);
            Assert.True(shell.IsShellVisible);

            sessions.Release();
            await submit;
        });
    }

    /// <summary>
    /// Sessiya SINSA belə ekran düzgün qalır — istifadəçi bayıra atılmır.
    /// Sessiya uğursuzluğu login-i rədd etmir (istifadəçi doğru kimlik göstərib).
    /// </summary>
    [Fact]
    public async Task Sessiya_xətası_ekranı_geri_qaytarmır()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = Build();
            var login = MakeLogin(sp, actor, nav, SystemRole.Ceo, new ThrowingSessions());

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.Equal("admin", nav.CurrentRoute);
            Assert.True(actor.IsAuthenticated);
            Assert.IsNotType<LoginStubView>(shell.CurrentView);
        });
    }

    // ─────────────── qurulma ───────────────

    private static (ShellViewModel Shell, CurrentActorContext Actor, NavigationService Nav, IServiceProvider Sp) Build()
    {
        var services = new ServiceCollection();
        var actor = new CurrentActorContext();
        var snackbar = new SnackbarMessageQueue(TimeSpan.FromSeconds(1));

        services.AddSingleton<ICurrentActorContext>(actor);
        services.AddSingleton(actor);
        services.AddSingleton(snackbar);
        services.AddTransient<LoginStubView>();
        services.AddTransient<AdminStubView>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(s => s.GetRequiredService<NavigationService>());
        services.AddSingleton<ShellViewModel>();

        var sp = services.BuildServiceProvider();
        var nav = sp.GetRequiredService<NavigationService>();
        nav.Register("login", typeof(LoginStubView));
        nav.Register("admin", typeof(AdminStubView));

        var shell = sp.GetRequiredService<ShellViewModel>();
        return (shell, actor, nav, sp);
    }

    private static LoginViewModel MakeLogin(
        IServiceProvider sp, CurrentActorContext actor, NavigationService nav,
        SystemRole role, ISessionLifecycle sessions) =>
        new(new SucceedingAuth(Guid.NewGuid(), role), nav, actor,
            NullLogger<LoginViewModel>.Instance, NoOverridePermissions.Instance,
            sp.GetRequiredService<SnackbarMessageQueue>(), sessions)
        {
            Username = "testuser",
            Password = "test-password",
        };

    private static Task RunStaAsync(Func<Task> body)
    {
        var tcs = new TaskCompletionSource<object?>();
        Sta.Run(() =>
        {
            try { body().GetAwaiter().GetResult(); tcs.SetResult(null); }
            catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }

    private sealed class LoginStubView : UserControl { }
    private sealed class AdminStubView : UserControl { }

    /// <summary>Yavaş DB yazısını təqlid edir — buraxılana qədər bitmir.</summary>
    private sealed class BlockingSessions : ISessionLifecycle
    {
        private readonly TaskCompletionSource<bool> _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.TrySetResult(true);

        public async Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile,
            CancellationToken ct = default)
        {
            Started.TrySetResult(true);
            await _gate.Task.ConfigureAwait(false);
        }

        public Task EndAsync(SessionEndReason reason, CancellationToken ct = default) => Task.CompletedTask;
        public void NotifyActivity() { }
        public bool HasActiveSession => Started.Task.IsCompleted;
        public event EventHandler<SessionEndedEventArgs>? SessionEnded { add { } remove { } }
    }

    private sealed class ThrowingSessions : ISessionLifecycle
    {
        public Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile,
            CancellationToken ct = default)
            => throw new InvalidOperationException("sessiya cədvəli əlçatmazdır");

        public Task EndAsync(SessionEndReason reason, CancellationToken ct = default) => Task.CompletedTask;
        public void NotifyActivity() { }
        public bool HasActiveSession => false;
        public event EventHandler<SessionEndedEventArgs>? SessionEnded { add { } remove { } }
    }

    private sealed class SucceedingAuth : IPasswordAuthenticator
    {
        private readonly Guid _empId;
        private readonly SystemRole _role;
        public SucceedingAuth(Guid empId, SystemRole role) { _empId = empId; _role = role; }

        public Task<PasswordLoginResult> LoginAsync(string u, string p, CancellationToken ct = default)
            => Task.FromResult(new PasswordLoginResult(
                PasswordLoginOutcome.Success, EmployeeId: _empId, TenantId: Guid.NewGuid(),
                StoreId: Guid.NewGuid(), Role: _role, FullName: "Test User", Username: u));

        public Task<PasswordChangeResult> ChangeOwnPasswordAsync(
            string username, string currentPassword, string newPassword, CancellationToken ct = default)
            => Task.FromResult(new PasswordChangeResult(PasswordChangeOutcome.Success));
    }
}
