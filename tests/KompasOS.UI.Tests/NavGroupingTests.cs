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
/// Yan menyunun QRUPLAŞDIRILMASI.
///
/// <para>
/// Root-da 37 naviqasiya elementi var və adsız 64 px relsdə onlar bir-birindən ayırd
/// edilə bilmirdi. Elementlər indi mövzu qruplarına bölünür və hər qrupun üstündə
/// başlıq/ayırıcı olur.
/// </para>
///
/// <para>
/// <b>Bu qruplaşdırmanın YEGANƏ təhlükəli tərəfi:</b> başlıq özü bir menyu sətridir.
/// Səhv yazılsa, icazəsi OLMAYAN istifadəçi boş qrupun başlığını görər — yəni görmədiyi
/// bölmənin MÖVCUDLUĞUNU öyrənər. Bu, «görmək = səlahiyyət» qaydasının incə pozuntusudur:
/// ekran açılmasa da, sistemin quruluşu sızır. Aşağıdakı testlər məhz bunu kilidləyir.
/// </para>
/// </summary>
public class NavGroupingTests
{
    /// <summary>
    /// Başlıq HEÇ VAXT tək qalmamalıdır — hər başlığın ardınca ən azı bir real element
    /// gəlməlidir. Bu, «boş qrupun başlığı görünmür» qaydasının birbaşa ifadəsidir və
    /// istənilən rol üçün doğru olmalıdır.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    public void No_group_header_is_ever_left_without_items(SystemRole role) => Sta.Run(() =>
    {
        var items = NavFor(role);

        for (var i = 0; i < items.Count; i++)
        {
            if (!items[i].IsHeader) continue;

            var next = i + 1 < items.Count ? items[i + 1] : null;
            Assert.True(
                next is not null && !next.IsHeader,
                $"«{items[i].TitleAz}» başlığının ardınca element YOXDUR ({role}) — " +
                "istifadəçi görmədiyi bölmənin mövcudluğunu öyrənir.");
        }
    });

    /// <summary>
    /// Başlıq naviqasiya hədəfi DEYİL. Route boş olmalıdır ki, «aktiv element hansıdır»
    /// müqayisəsi ona heç vaxt uyğun gəlməsin və klik heç yerə aparmasın.
    ///
    /// <para>
    /// <b>İkon BOŞ SƏTİR DEYİL, <c>None</c>-dur (2026-09-21).</b> Şablon hər sətir üçün
    /// <c>PackIcon</c> qurur və <c>Kind</c> enum-dur; boş sətir enum-a çevrilə bilmir və
    /// WPF hər menyu qurulmasında bağlantı xətası yazırdı — menyuda neçə başlıq varsa,
    /// o qədər. <c>PackIconKind.None</c> həqiqi üzvdür və heç nə çəkmir, yəni görüntü
    /// eynidir. Test də «görünən ikon yoxdur» qaydasını indi bu formada kilidləyir.
    /// </para>
    /// </summary>
    [Fact]
    public void Group_headers_carry_no_route_and_no_visible_icon() => Sta.Run(() =>
    {
        var headers = NavFor(SystemRole.Root).Where(i => i.IsHeader).ToList();

        Assert.NotEmpty(headers);
        Assert.All(headers, h =>
        {
            Assert.Equal(string.Empty, h.Route);
            Assert.Equal("None", h.IconKind);
            Assert.False(string.IsNullOrWhiteSpace(h.TitleAz));
        });
    });

    /// <summary>
    /// Qruplaşdırma İCAZƏ MƏNTİQİNƏ toxunmamalıdır — struktur qadağalar qüvvədə qalır.
    ///
    /// <para>
    /// <b>«Root HƏR ŞEYİ görür» YOXLANMIR, çünki bu DOĞRU DEYİL.</b> İlk yazılışda burada
    /// «hər rolun menyusu Root-un menyusunun alt-çoxluğudur» iddiası vardı və test SINDI —
    /// haqlı olaraq. <c>can_verify_returns</c> anti-fraud kataloqunda <c>is_camera_only</c>
    /// işarəlidir, yəni onu YALNIZ kamera rolu daşıya bilir; Root onu daşımır və «Qayıdış
    /// Təsdiqi» elementini GÖRMÜR. Bu, səhv deyil — vəzifə ayrılığının qəsdən nəticəsidir
    /// (K-05). Rolların menyuları iyerarxiya deyil, KƏSİŞƏN çoxluqlardır.
    /// </para>
    /// </summary>
    [Fact]
    public void Grouping_did_not_widen_what_a_limited_role_can_see() => Sta.Run(() =>
    {
        var manager = Routes(SystemRole.StoreManager);
        var camera = Routes(SystemRole.CameraOperator);

        // Struktur qadağalar (CLAUDE.md): Mağaza Meneceri bunları HEÇ VAXT görməməlidir.
        foreach (var forbidden in new[] { "fines-review", "fine-management", "leave-verification", "sync-conflicts" })
            Assert.DoesNotContain(forbidden, manager);

        // Kamera operatoru cərimə yaza/nəşr edə bilməz — onun işi yalnız təsdiqdir.
        foreach (var forbidden in new[] { "fine-management", "monthly-reports", "root" })
            Assert.DoesNotContain(forbidden, camera);

        // Qruplaşdırma real elementi itirməməlidir: hər rolun ən azı profili var.
        Assert.NotEmpty(manager);
        Assert.NotEmpty(camera);
    });

    /// <summary>Real marşrut iki dəfə görünsə, menyuda təkrar sətir olardı.</summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    public void Routes_stay_unique_after_grouping(SystemRole role) => Sta.Run(() =>
    {
        var routes = Routes(role);
        Assert.Equal(routes.Count, routes.Distinct(StringComparer.Ordinal).Count());
    });

    /// <summary>
    /// Profil hər kəs üçün BİRİNCİ sətirdir və qrupsuzdur — istifadəçi öz profilini
    /// başlıqların arasında axtarmamalıdır.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    public void Profile_is_always_the_first_row_and_ungrouped(SystemRole role) => Sta.Run(() =>
    {
        var items = NavFor(role);

        Assert.NotEmpty(items);
        Assert.Equal("profile", items[0].Route);
        Assert.False(items[0].IsHeader);
    });

    /// <summary>Eyni başlıq iki dəfə yazılsa menyu iki eyni bölmə göstərərdi.</summary>
    [Fact]
    public void Group_headers_are_unique() => Sta.Run(() =>
    {
        var titles = NavFor(SystemRole.Root).Where(i => i.IsHeader).Select(i => i.TitleAz).ToList();

        Assert.Equal(titles.Count, titles.Distinct(StringComparer.Ordinal).Count());
    });

    // ------- helpers -------

    private static IReadOnlyList<string> Routes(SystemRole role) =>
        NavFor(role).Where(i => !i.IsHeader).Select(i => i.Route).ToList();

    private static IReadOnlyList<NavItem> NavFor(SystemRole role)
    {
        var (shell, actor) = BuildShell();
#pragma warning disable CS0618 // test scope-u
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618
        return shell.NavItems.ToList();
    }

    private static (ShellViewModel shell, CurrentActorContext actor) BuildShell()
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

        var sp = services.BuildServiceProvider();
        return (sp.GetRequiredService<ShellViewModel>(), actor);
    }

    private sealed class StubView : UserControl { }
}
