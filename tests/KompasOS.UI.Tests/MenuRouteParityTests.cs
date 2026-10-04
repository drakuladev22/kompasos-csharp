using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// MENYU ↔ MARŞRUT PARİTETİ — «görmək = səlahiyyət» qaydasının maşınla yoxlanan forması.
///
/// <para>
/// Menyu elementi <c>ShellViewModel.RefreshNavItems</c>-də, marşrut qapısı isə
/// <c>App.xaml.cs</c>-dəki <c>nav.Register(...)</c>-dədir. İki ayrı yerdə yazıldıqları üçün
/// vaxtla ayrılırlar və ayrıldıqda İKİ FƏRQLİ ZƏRƏR verirlər:
/// </para>
/// <list type="number">
///   <item><b>Menyu marşrutdan GENİŞ</b> (Y-53) — istifadəçi elementi görür, klikləyir və
///     izahsız rədd alır. Beş elementdə belə idi: <c>support-inbox</c>, <c>documents</c>,
///     <c>catalog</c>, <c>dashboard-builder</c>, <c>analytics</c>.</item>
///   <item><b>Menyu marşrutdan DAR</b> (Y-54) — istifadəçinin icazəsi VAR, amma element
///     yoxdur, yəni funksiyaya HEÇ CÜR çata bilmir. «Brend» və «Kamera Seçimi»ndə belə idi:
///     marşrutlar CEO-ya icazə verirdi, menyu isə ROOT_ONLY bayrağı tələb edirdi.</item>
/// </list>
///
/// <para>
/// <b>Niyə mətn müqayisəsi deyil, DAVRANIŞ müqayisəsi:</b> hər rol üçün menyu qurulur və
/// hər element üçün naviqasiyanın HƏQİQƏTƏN baş tutduğu yoxlanılır. Beləliklə test qapıların
/// necə yazıldığından asılı olmur — yalnız nəticəyə baxır.
/// </para>
/// </summary>
public class MenuRouteParityTests
{
    /// <summary>
    /// Menyuda görünən HƏR element açıla bilməlidir. Bu, Y-53-ün birbaşa ifadəsidir.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    public void Every_visible_menu_item_can_actually_be_opened(SystemRole role) => Sta.Run(() =>
    {
        var (shell, nav, actor) = Build();
        Authenticate(actor, role);

        var unreachable = new List<string>();

        foreach (var item in shell.NavItems.Where(i => !i.IsHeader).ToList())
        {
            nav.NavigateTo(item.Route);
            if (!string.Equals(nav.CurrentRoute, item.Route, StringComparison.Ordinal))
                unreachable.Add($"{item.Route} («{item.TitleAz}»)");
        }

        Assert.True(unreachable.Count == 0,
            $"{role}: menyuda görünür, amma AÇILMIR — istifadəçi klikləyib izahsız rədd alır:\n  "
            + string.Join("\n  ", unreachable));
    });

    /// <summary>
    /// Login-dən sonra istifadəçi HƏMİŞƏ bir ekrana düşməlidir (Y-64).
    ///
    /// <para>
    /// Əvvəl `admin` marşrutu rədd olunanda `NavigateTo` heç nə etmirdi: `CurrentView`
    /// LoginView olaraq qalır, `IsShellVisible` isə artıq `true` olurdu — «uğurlu giriş»
    /// yazısı ilə birlikdə boş ekran. Bu, defolt rollarda görünmür, yalnız fərdi REVOKE
    /// halında üzə çıxır.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    public void Every_role_has_at_least_one_reachable_screen(SystemRole role) => Sta.Run(() =>
    {
        var (shell, nav, actor) = Build();
        Authenticate(actor, role);

        var reachable = shell.NavItems
            .Where(i => !i.IsHeader)
            .Count(i =>
            {
                nav.NavigateTo(i.Route);
                return string.Equals(nav.CurrentRoute, i.Route, StringComparison.Ordinal);
            });

        Assert.True(reachable > 0, $"{role} üçün açıla bilən heç bir ekran yoxdur.");
    });

    /// <summary>
    /// Y-55 — ana səhifəyə qayıdış. Panelə icazəsi olan rol onu menyuda GÖRMƏLİDİR,
    /// əks halda hər hansı bölməyə keçdikdən sonra yalnız çıxıb yenidən girməklə qayıda bilir.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    public void Roles_that_can_open_the_dashboard_see_it_in_the_menu(SystemRole role) => Sta.Run(() =>
    {
        var (shell, nav, actor) = Build();
        Authenticate(actor, role);

        nav.NavigateTo("admin");
        var canOpen = string.Equals(nav.CurrentRoute, "admin", StringComparison.Ordinal);

        if (!canOpen) return; // bu rol paneli aça bilmir — menyuda da olmamalıdır, ayrı test bunu tutur

        Assert.Contains(shell.NavItems, i => i.Route == "admin");
    });

    /// <summary>
    /// Çox-filiallı müqayisə filiala bağlı rola NƏ menyuda, NƏ marşrutda açılmır (canlı QA, 2026-10-04).
    /// Use-case onu yalnız bütün filialları görən aktora verir (<c>RequireAllStores</c>); menyu və
    /// marşrut isə yalnız flag-ə baxırdı — mağaza meneceri «Müqayisə»ni açıb «texniki xəta» alırdı.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    [InlineData(SystemRole.Seller)]
    public void A_store_bound_role_never_sees_the_multi_store_benchmark(SystemRole role) => Sta.Run(() =>
    {
        var (shell, nav, actor) = Build();
        Authenticate(actor, role);
        // Flag-i açıq veririk ki, qapını yalnız filial əhatəsi bağlasın.
        actor.SetOverrides(new HashSet<Permission> { Permission.CanViewEmployeeReports }, new HashSet<Permission>());

        Assert.DoesNotContain(shell.NavItems, i => i.Route == "benchmark");
        nav.NavigateTo("benchmark");
        Assert.NotEqual("benchmark", nav.CurrentRoute);
    });

    // ------- helpers -------

    /// <summary>
    /// Rol REAL girişdəki filial əhatəsi ilə autentifikasiya olunur (<see cref="StoreScope.ForRole"/>).
    /// Əvvəl hər rol AllStores alırdı və test filiala bağlı rolun görə bilmədiyi ekranları tuta bilmirdi.
    /// </summary>
    private static void Authenticate(CurrentActorContext actor, SystemRole role)
    {
#pragma warning disable CS0618 // test scope-u
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        var stores = StoreScope.ForRole(tenant, role, Guid.NewGuid(), assignedStoreIds: null)!;
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, tenant, stores);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Shell + naviqasiya. Marşrutlar İSTEHSALAT qeydiyyatı ilə EYNİ siyasətlərlə qurulur —
    /// siyasətlər burada təkrar yazılsaydı test öz nüsxəsini yoxlayardı, istehsalatı yox.
    /// </summary>
    private static (ShellViewModel shell, NavigationService nav, CurrentActorContext actor) Build()
    {
        var services = new ServiceCollection();
        var actor = new CurrentActorContext();

        services.AddSingleton<ICurrentActorContext>(actor);
        services.AddSingleton(actor);
        services.AddSingleton(new SnackbarMessageQueue(TimeSpan.FromSeconds(1)));
        services.AddTransient<StubView>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<ShellViewModel>();

        var sp2 = services.BuildServiceProvider();
        var nav = sp2.GetRequiredService<NavigationService>();

        // Ekran tipləri stub ilə əvəzlənir (real view-lar DI qrafı tələb edir), SİYASƏTLƏR isə
        // istehsalat cədvəlindən OLDUĞU KİMİ götürülür — test yoxladığı qapını özü yazmır.
        foreach (var r in ProductionRoutePolicies.All)
            nav.Register(r.Route, typeof(StubView), r.Policy);

        return (sp2.GetRequiredService<ShellViewModel>(), nav, actor);
    }

    private sealed class StubView : UserControl { }
}
