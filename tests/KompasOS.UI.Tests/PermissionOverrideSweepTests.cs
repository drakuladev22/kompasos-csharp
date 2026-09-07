using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Tests;

/// <summary>
/// «GÖRMƏK = SƏLAHİYYƏT» qaydasının bütün UI qatında tətbiqi.
///
/// <para>
/// <b>BUG SİNFİ:</b> ViewModel-lər icazəni <c>PermissionCatalog.DefaultsByRole[rol]</c>
/// ilə yoxlayırdı — yəni YALNIZ ROL-DEFOLTU. Domen isə fərdi override-a üstünlük verir
/// (DENY &gt; GRANT &gt; rol-defolt). Nəticə iki istiqamətdə səhv idi:
/// </para>
/// <list type="bullet">
/// <item>fərdi <b>GRANT</b> almış istifadəçi bölməni/düyməni GÖRMÜRDÜ;</item>
/// <item>fərdi <b>REVOKE</b> olunmuş istifadəçi onu GÖRÜRDÜ və klikləyəndə izahsız
/// <c>UnauthorizedAccessException</c> alırdı.</item>
/// </list>
/// <para>
/// Üstəlik indeksator (<c>[rol]</c>) kataloqda olmayan rol üçün
/// <c>KeyNotFoundException</c> atıb bütün ekranı/naviqasiyanı sındırırdı.
/// </para>
/// <para>
/// Bu qüsur ayrı-ayrı fayllarda üç dəfə düzəldilib (FineManagement, FinesReview,
/// CatalogManagement), lakin daha 8 yerdə qalmışdı. Aşağıdakı «süpürgə» testi
/// mənbə kodunu tarayır ki, naxış GERİ QAYITMASIN — hər yeni ViewModel-i əl ilə
/// yoxlamaq lazım deyil.
/// </para>
/// </summary>
public class PermissionOverrideSweepTests
{
    /// <summary>
    /// Şərh sətirləri (`///`, `//`) sayılmır — düzəldilmiş fayllar bug-ı məhz şərhdə
    /// sənədləşdirir və onları yenidən «pozuntu» kimi göstərmək testi faydasız edərdi.
    /// </summary>
    [Fact]
    public void No_ViewModel_Gates_On_Role_Defaults_Instead_Of_Effective_Permissions()
    {
        var offenders = new List<string>();

        foreach (var file in EnumerateViewModels())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                if (!lines[i].Contains("DefaultsByRole[", StringComparison.Ordinal)) continue;

                offenders.Add($"{Path.GetFileName(file)}:{i + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            "ViewModel icazəni rol-defoltundan yoxlayır — fərdi grant/revoke nəzərə alınmır " +
            "(«görmək = səlahiyyət» pozuntusu). `ICurrentActorContext.HasPermission` istifadə edin:\n  " +
            string.Join("\n  ", offenders));
    }

    [Fact]
    public void The_Sweep_Actually_Scans_ViewModels()
    {
        // Yol səhv olsa yuxarıdakı test heç nə tapmayıb sükutla keçərdi.
        Assert.True(EnumerateViewModels().Count() > 30);
    }

    // ─────────────── davranış yoxlaması ───────────────

    /// <summary>
    /// Sidebar menyusu — bug-ın ƏN GENİŞ təsir sahəsi (25 çağırış yeri).
    /// Fərdi revoke menyu elementini GİZLƏTMƏLİDİR.
    /// </summary>
    [Fact]
    public void Sidebar_Hides_A_Section_Whose_Permission_Was_Individually_Revoked() => Sta.Run(() =>
    {
        var withDefault = BuildShell(Actor(SystemRole.HrAdmin));

        // «İşçilər» İKİ flag-dən BİRİNİ tələb edir (marşrutla eyni:
        // `AnyOf(CanManageEmployees, CanViewEmployeeReports)`), ona görə elementi
        // gizlətmək üçün HƏR İKİSİ geri alınmalıdır. Yalnız birini almaq elementi
        // gizlətsəydi, istifadəçinin İCAZƏSİ OLAN ekran menyudan itərdi — #60-ın özü.
        var revoked = BuildShell(Actor(SystemRole.HrAdmin,
            denied: Permission.CanManageEmployees, denied2: Permission.CanViewEmployeeReports));

        // Rol-defoltu HrAdmin üçün TRUE-dur — köhnə kod hər iki halda elementi göstərirdi.
        Assert.Contains(Permission.CanManageEmployees, PermissionCatalog.DefaultsByRole[SystemRole.HrAdmin]);

        Assert.Contains(withDefault.NavItems, n => n.Route == "employees");
        Assert.DoesNotContain(revoked.NavItems, n => n.Route == "employees");
    });

    /// <summary>Fərdi grant rol-defoltunda olmayan bölməni AÇMALIDIR.</summary>
    [Fact]
    public void Sidebar_Shows_A_Section_Granted_By_An_Individual_Override() => Sta.Run(() =>
    {
        var plain = BuildShell(Actor(SystemRole.Admin));
        var granted = BuildShell(Actor(SystemRole.Admin, granted: Permission.CanManageEmployees));

        if (PermissionCatalog.DefaultsByRole[SystemRole.Admin].Contains(Permission.CanManageEmployees))
            return;   // rol onsuz da daşıyırsa bu ssenari mənasızdır

        Assert.DoesNotContain(plain.NavItems, n => n.Route == "employees");
        Assert.Contains(granted.NavItems, n => n.Route == "employees");
    });

    // ─────────────── köməkçilər ───────────────

    private static IEnumerable<string> EnumerateViewModels()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI")))
            dir = dir.Parent;

        if (dir is null) return Array.Empty<string>();
        return Directory.EnumerateFiles(
            Path.Combine(dir.FullName, "src", "KompasOS.UI", "ViewModels"), "*.cs", SearchOption.AllDirectories);
    }

    /// <param name="denied2">
    /// İkinci geri alınan flag — bəzi menyu elementləri İKİ flag-dən birini qəbul edir
    /// (marşrutla eyni), ona görə onları gizlətmək üçün hər ikisi alınmalıdır.
    /// </param>
    private static CurrentActorContext Actor(
        SystemRole role, Permission? granted = null, Permission? denied = null,
        Permission? denied2 = null)
    {
        var actor = new CurrentActorContext();
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, actor.CurrentScope, actor.CurrentStoreScope);

        var deniedSet = new HashSet<Permission>();
        if (denied is Permission d) deniedSet.Add(d);
        if (denied2 is Permission d2) deniedSet.Add(d2);

        actor.SetOverrides(
            granted is Permission g ? new HashSet<Permission> { g } : new HashSet<Permission>(),
            deniedSet);
        return actor;
    }

    /// <summary>`AuthGuardRegressionTests.BuildShell` ilə eyni naxış — Shell konstruktoru
    /// naviqasiya servisinə abunə olduğu üçün `null` ötürülə bilmir.</summary>
    private static ShellViewModel BuildShell(CurrentActorContext actor)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICurrentActorContext>(actor);
        services.AddSingleton(actor);
        services.AddSingleton(new SnackbarMessageQueue(TimeSpan.FromSeconds(1)));
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<ShellViewModel>();

        var shell = services.BuildServiceProvider().GetRequiredService<ShellViewModel>();
        shell.RefreshNavItems();
        return shell;
    }
}
