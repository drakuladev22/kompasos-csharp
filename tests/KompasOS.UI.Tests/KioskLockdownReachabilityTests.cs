using System;
using System.Linq;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-13 — kiosk lockdown-un ƏHATƏSİ.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> lockdown <c>Seller or CameraOperator</c> üçün tətbiq
/// olunurdu və bütün yan menyunu gizlədirdi. <c>can_verify_returns</c> flag-i isə YALNIZ
/// kamera operatorundadır — nəticədə «Qayıdış Təsdiqi» ekranı HEÇ BİR rola əlçatmaz idi
/// və 3 addımlı icazə axını heç vaxt tamamlanmırdı. Ekran mövcud idi, marşrutu vardı,
/// DI-da qeydiyyatdan keçmişdi — sadəcə heç kim ona çata bilmirdi.
/// </para>
///
/// <para>
/// <b>Niyə <c>--capture-screens</c> bunu tutmadı:</b> həmin diaqnostika Root bootstrap ilə
/// işləyir və marşrut siyasətini yan keçir; ekran orada AÇILIR. Əlçatanlığı yalnız REAL
/// rol ilə yoxlamaq göstərir — bu testlərin mövcudluq səbəbi budur.
/// </para>
/// </summary>
public class KioskLockdownReachabilityTests
{
    /// <summary>Kamera operatoru öz iş ekranını menyuda GÖRMƏLİDİR.</summary>
    [Fact]
    public void The_camera_operator_can_reach_the_return_verification_screen() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell();

        Authenticate(actor, SystemRole.CameraOperator);

        Assert.False(shell.IsKioskLocked);
        Assert.True(shell.IsShellVisible);
        Assert.Contains(shell.NavItems, i => i.Route == "leave-verification");
    });

    /// <summary>
    /// Satıcı üçün kiosk davranışı DƏYİŞMƏMƏLİDİR — onun kioskla təması giriş/çıxışdır,
    /// tam ekran doğru davranışdır.
    /// </summary>
    [Fact]
    public void The_seller_stays_locked_into_the_kiosk() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell();

        Authenticate(actor, SystemRole.Seller);

        Assert.True(shell.IsKioskLocked);
        Assert.False(shell.IsShellVisible);
        Assert.Empty(shell.NavItems);
    });

    /// <summary>
    /// Kamera operatoru menyuda YALNIZ öz icazələrinə uyğun elementləri görür — kilidin
    /// açılması ona admin bölmələrini AÇMAMALIDIR («görmək = səlahiyyət»).
    /// </summary>
    [Fact]
    public void Unlocking_the_operator_does_not_expose_admin_sections() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell();

        Authenticate(actor, SystemRole.CameraOperator);

        var forbidden = new[] { "users", "positions", "root", "audit", "backup", "db-switch" };
        Assert.DoesNotContain(shell.NavItems, i => forbidden.Contains(i.Route));
    });

    /// <summary>
    /// K-13-ün ikinci yarısı: <c>sync-conflicts</c> də əlçatmaz idi, lakin BAŞQA səbəbdən —
    /// <c>can_resolve_sync_conflicts</c> defolt rolu <c>CameraOperator</c> idi, halbuki
    /// canlı <c>permission_flags</c> cədvəlində həmin flag məhz kamera rolundan QADAĞANdır
    /// (<c>excludes_camera_role</c>). K-05 defolt rolları düzəltdi; bu test nəticəni kilidləyir.
    /// </summary>
    [Fact]
    public void The_hr_admin_can_reach_the_sync_conflicts_screen() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell();

        Authenticate(actor, SystemRole.HrAdmin);

        Assert.Contains(shell.NavItems, i => i.Route == "sync-conflicts");
    });

    /// <summary>Kamera operatoru sync konfliktlərini GÖRMƏMƏLİDİR (vəzifə ayrılığı).</summary>
    [Fact]
    public void The_camera_operator_cannot_reach_sync_conflicts() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell();

        Authenticate(actor, SystemRole.CameraOperator);

        Assert.DoesNotContain(shell.NavItems, i => i.Route == "sync-conflicts");
    });

    /// <summary>Autentifikasiyadan əvvəl menyu boşdur və shell gizlidir.</summary>
    [Fact]
    public void Nothing_is_visible_before_authentication() => Sta.Run(() =>
    {
        var (shell, _) = BuildShell();

        Assert.False(shell.IsShellVisible);
        Assert.Empty(shell.NavItems);
    });

    // ------- helpers -------

    private static void Authenticate(CurrentActorContext actor, SystemRole role)
    {
#pragma warning disable CS0618 // test scope-u
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618
    }

    private static (ShellViewModel shell, CurrentActorContext actor) BuildShell()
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
        return (sp.GetRequiredService<ShellViewModel>(), actor);
    }

    private sealed class StubView : UserControl { }
}
