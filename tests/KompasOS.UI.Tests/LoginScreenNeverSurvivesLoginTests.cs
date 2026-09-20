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
/// GİRİŞ FORMU AÇIQ SESSİYANIN İÇİNDƏ QALA BİLMƏZ.
///
/// <para>
/// <b>Nə sınmışdı:</b> istifadəçi daxil olurdu, header və yan menyu açılırdı
/// (<c>IsShellVisible</c> <c>true</c>), mərkəzdəki <c>ContentControl</c>-da isə HƏLƏ DƏ
/// giriş formu dururdu. İstifadəçi «panellər açıldı, amma login ekranı getmədi» görürdü.
/// </para>
///
/// <para>
/// <b>Kök səbəb:</b> <c>login</c> marşrutu <see cref="RouteAccessPolicy.PreAuth"/>-dur və
/// icazə yoxlaması pre-auth marşrutlara ŞƏRTSİZ «keç» deyirdi — daxil olmuş aktor üçün də.
/// Bir neçə yol oraya aparırdı (şirkət dəyişəndə ekranın yenidən yüklənməsi, lisenziya
/// blokunun açılması, girişin ortasında atılan istisna). Hər çağıranı ayrıca düzəltmək
/// kifayət etməzdi — qapı naviqasiyanın özündə qoyulub, ona görə testlər də MƏHZ həmin
/// struktur zəmanəti yoxlayır.
/// </para>
/// </summary>
public class LoginScreenNeverSurvivesLoginTests
{
    [Fact]
    public async Task Girişdən_sonra_ekran_login_OLMUR()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = Build();
            var login = MakeLogin(sp, actor, nav, SystemRole.Ceo);

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.True(shell.IsShellVisible);
            Assert.NotEqual("login", nav.CurrentRoute);
            Assert.IsNotType<LoginStubView>(shell.CurrentView);
        });
    }

    /// <summary>
    /// Struktur zəmanət: sessiya açıqdırsa giriş formuna keçid RƏDD EDİLİR və cari ekran
    /// olduğu kimi qalır. Bu, qüsuru çağırandan ASILI OLMADAN imkansız edir.
    /// </summary>
    [Fact]
    public async Task Sessiya_açıqdırsa_login_marşrutu_rədd_edilir()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = Build();
            await MakeLogin(sp, actor, nav, SystemRole.Ceo).SubmitCommand.ExecuteAsync(null);

            var routeBefore = nav.CurrentRoute;
            var viewBefore = shell.CurrentView;
            var blocked = 0;
            nav.LoginWhileAuthenticatedBlocked += (_, _) => blocked++;

            nav.NavigateTo("login");

            Assert.Equal(1, blocked);
            Assert.Equal(routeBefore, nav.CurrentRoute);
            Assert.Same(viewBefore, shell.CurrentView);
        });
    }

    /// <summary>
    /// ŞİRKƏT DƏYİŞƏNDƏ giriş formu dirilmir.
    ///
    /// <para>
    /// Konkret yol: <c>SetAuthenticatedActor</c> <c>AuthChanged</c> atəşləyir və shell
    /// açılır, LAKİN marşrut hələ <c>login</c>-dir. Bu anda ikinci <c>AuthChanged</c>
    /// gəlsə (şirkət təyinatı) <c>ReloadCurrentViewForNewTenant</c> cari marşrutu —
    /// yəni <c>login</c>-i — YENİDƏN çəkirdi. Üstəlik o, əvvəlcə <c>CurrentView = null</c>
    /// edir, yəni forma sıfırlanmış halda geri gəlirdi.
    /// </para>
    /// </summary>
    [Fact]
    public void Şirkət_dəyişəndə_login_ekranı_yenidən_çəkilmir()
    {
        Sta.Run(() =>
        {
            var (shell, actor, nav, _) = Build();

            // Rol Root-dur: şirkət seçimi YALNIZ vendor Root sessiyasında mümkündür,
            // yəni bu yol da məhz Root-un başına gəlirdi.
            nav.NavigateTo("login");
            actor.SetAuthenticatedActor(
                Guid.NewGuid(), SystemRole.Root,
                TenantScope.Root, StoreScope.AllStores(TenantScope.Create(Guid.NewGuid())));

            var viewAfterAuth = shell.CurrentView;

            // İkinci AuthChanged — şirkət dəyişir.
            actor.SetActingTenant(Guid.NewGuid());

            // Ekran sıfırlanmamalı, giriş formu yenidən qurulmamalıdır.
            Assert.NotNull(shell.CurrentView);
            Assert.Same(viewAfterAuth, shell.CurrentView);
        });
    }

    /// <summary>
    /// Qapı ÇOX GENİŞ bağlanmayıb: çıxışdan sonra giriş ekranı normal açılır.
    /// Çıxış axınları əvvəl <c>SignOut()</c> çağırır, yəni bu nöqtədə sessiya yoxdur.
    /// </summary>
    [Fact]
    public async Task Çıxışdan_sonra_login_ekranı_normal_açılır()
    {
        await RunStaAsync(async () =>
        {
            var (shell, actor, nav, sp) = Build();
            await MakeLogin(sp, actor, nav, SystemRole.Ceo).SubmitCommand.ExecuteAsync(null);
            Assert.NotEqual("login", nav.CurrentRoute);

            actor.SignOut();
            nav.NavigateTo("login");

            Assert.Equal("login", nav.CurrentRoute);
            Assert.IsType<LoginStubView>(shell.CurrentView);
            Assert.False(shell.IsShellVisible);
        });
    }

    /// <summary>
    /// Autentifikasiya olunmamış aktor üçün heç nə dəyişmir — login yeganə açıq qapıdır.
    /// </summary>
    [Fact]
    public void Sessiyasız_login_marşrutu_açıqdır()
    {
        Sta.Run(() =>
        {
            var (shell, actor, nav, _) = Build();

            nav.NavigateTo("login");

            Assert.False(actor.IsAuthenticated);
            Assert.Equal("login", nav.CurrentRoute);
            Assert.IsType<LoginStubView>(shell.CurrentView);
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
        // Marşrutlar üçün FƏRQLİ tiplər: eyni stub işlədilsəydi «login qaldı» ilə
        // «admin açıldı» bir-birindən ayırd edilə bilməzdi və test heç nə sübut etməzdi.
        services.AddTransient<LoginStubView>();
        services.AddTransient<AdminStubView>();
        services.AddTransient<ProfileStubView>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<ShellViewModel>();

        var sp = services.BuildServiceProvider();
        var nav = sp.GetRequiredService<NavigationService>();
        nav.Register("login", typeof(LoginStubView));
        nav.Register("admin", typeof(AdminStubView));
        nav.Register("profile", typeof(ProfileStubView));

        var shell = sp.GetRequiredService<ShellViewModel>();
        return (shell, actor, nav, sp);
    }

    private static LoginViewModel MakeLogin(
        IServiceProvider sp, CurrentActorContext actor, NavigationService nav, SystemRole role) =>
        new(new SucceedingAuth(Guid.NewGuid(), role), nav, actor,
            NullLogger<LoginViewModel>.Instance, NoOverridePermissions.Instance,
            sp.GetRequiredService<SnackbarMessageQueue>())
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
    private sealed class ProfileStubView : UserControl { }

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
