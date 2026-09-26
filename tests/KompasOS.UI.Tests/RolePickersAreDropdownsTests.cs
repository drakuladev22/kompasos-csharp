using System;
using System.IO;
using System.Linq;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «VƏZİFƏ KODU YAZIRAM — DROPDOWN OLSUN, HARDA MƏNTİQLİDİRSƏ» — mənbə-yoxlaması.
///
/// <para>
/// <b>Nə sınmışdı:</b>
/// <list type="bullet">
///   <item>«Vəzifə dəyişdir» — rol kodu ƏL İLƏ yazılırdı
///         («Yeni rol kodu daxil edin. Yol verilənlər: Admin, HrAdmin, …»).</item>
///   <item>«Yeni rol yarat» — baza pilləsi <c>SystemRole.Seller</c>-ə HARDCODE idi,
///         yaradan adam onu seçə bilmirdi.</item>
///   <item>«Toplu əməliyyatlar» — rol siyahısında <c>Root</c> DA vardı, yəni HR admini
///         işçiləri təchizatçı pilləsinə qaldırmağa cəhd edə bilirdi.</item>
///   <item>İlk quraşdırma sehrbazı — rol siyahısı XAML-də sabit idi və İNGİLİSCƏ
///         alias-lar (<c>STORE_MANAGER</c>, <c>SELLER</c>) yazılmışdı; bazaya kanonik
///         olmayan kod düşürdü.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə mənbə-yoxlaması:</b> hamısı WPF modal/ComboBox davranışıdır — başsız qoşucuda
/// <c>ShowDialog()</c> işləmir. Qapı reqressiyanı tutur, eyni naxış
/// <c>NoNativeMessageBoxTests</c>-dədir.
/// </para>
/// </summary>
public class RolePickersAreDropdownsTests
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "src", "KompasOS.UI" }.Concat(parts).ToArray()));

    /// <summary>Vəzifə dəyişikliyi siyahıdan seçilir, yazılmır.</summary>
    [Fact]
    public void Changing_an_employee_position_uses_a_dropdown()
    {
        var src = Read("ViewModels", "Users", "UserManagementViewModel.cs");
        Assert.Contains("ChoiceInputWindow.Prompt", src, StringComparison.Ordinal);
        Assert.DoesNotContain("Yeni rol kodu daxil edin", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// Siyahı aktordan AŞAĞI pillələrlə məhdudlaşır. Bu, <c>RoleGuard.CanActOn</c>-un UI
    /// güzgüsüdür: «görmək = səlahiyyətin olması» — rədd ediləcək seçim heç görünməməlidir.
    ///
    /// <para>
    /// 2026-09-26: süzgəc TƏK mənbəyə köçdü (<c>AssignablePositions.For</c>) — əvvəl hər ekran
    /// enum-dan öz nüsxəsini qururdu (<c>(int)r &gt; (int)_actor.ActorRole</c>) və seçilən rol
    /// üçün yaddaşda təsadüfi ID-li vəzifə yaradırdı. Süzgəcin DAVRANIŞI
    /// <c>AssignablePositionsTests</c>-dədir; burada iki ekranın ona bağlı olduğu yoxlanılır.
    /// </para>
    /// </summary>
    [Fact]
    public void The_position_dropdown_only_offers_roles_below_the_actor()
    {
        var src = Read("ViewModels", "Users", "UserManagementViewModel.cs");
        Assert.Contains("AssignablePositions.For(_actor.ActorRole", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>ƏSAS QAPI:</b> toplu əməliyyatlarda rol siyahısı da süzülür. Əvvəl
    /// <c>Enum.GetValues&lt;SystemRole&gt;()</c> olduğu kimi əlavə olunurdu və
    /// <c>Root</c> siyahıda görünürdü.
    /// </summary>
    [Fact]
    public void The_bulk_role_dropdown_is_filtered_by_the_actor_tier()
    {
        var src = Read("ViewModels", "Employees", "BulkOperationsViewModel.cs");
        Assert.Contains("AssignablePositions.For(_actor.ActorRole", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// Yazıya gedən vəzifə YADDAŞDA uydurulmur. <c>Position.CreateSystemRole</c> təsadüfi
    /// ID verir və baza onu <c>employees_position_id_fkey</c> ilə rədd edir — 2026-09-25-də
    /// vəzifə dəyişikliyi məhz buna görə heç vaxt baş tutmurdu. Fabrik yalnız sintetik İCAZƏ
    /// aktoru üçün qalır (<c>SynthActor</c>).
    /// </summary>
    [Theory]
    [InlineData("ViewModels/Users/UserManagementViewModel.cs", "CreateSystemRole(picked)")]
    [InlineData("ViewModels/Employees/BulkOperationsViewModel.cs", "NewPosition: Position.CreateSystemRole")]
    public void A_position_change_never_writes_a_synthetic_position(string relativePath, string forbidden)
    {
        // Şərhlər ÇIXARILIR: düzəlişin izahı köhnə çağırışı hərfi xatırladır və skan onu
        // «pozuntu» sanardı — qapı yalnız KODA baxmalıdır.
        var code = System.Text.RegularExpressions.Regex.Replace(
            Read(relativePath.Split('/')), @"//[^\n]*", string.Empty);
        Assert.DoesNotContain(forbidden, code, StringComparison.Ordinal);
    }

    /// <summary>Yeni rolun baza pilləsi seçilir — artıq Satıcıya hardcode deyil.</summary>
    [Fact]
    public void Creating_a_custom_role_asks_for_its_base_tier()
    {
        var src = Read("ViewModels", "Positions", "PositionManagementViewModel.cs");
        Assert.Contains("PromptForBaseTier", src, StringComparison.Ordinal);
        Assert.DoesNotContain("new RoleDraft(code, name, SystemRole.Seller)", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// Sehrbazın rol siyahısı ViewModel-dən gəlir, XAML-də sabit sətir massivi deyil —
    /// yalnız belə olanda kod kanonik qala bilir.
    /// </summary>
    [Fact]
    public void The_first_run_wizard_role_list_comes_from_the_single_source()
    {
        var xaml = Read("Views", "Onboarding", "FirstRunSetupWizard.xaml");
        Assert.Contains("{Binding InviteRoleOptions}", xaml, StringComparison.Ordinal);
        // İngiliscə alias-lar XAML-dən tamamilə çıxıb.
        Assert.DoesNotContain("STORE_MANAGER", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CAMERA_OPERATOR", xaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// Rol etiketləri TƏK mənbədən gəlir. İkinci nüsxə saxlanılsaydı yenidən sürüşərdi —
    /// bir dəfə artıq olub: «Kamera Operatoru» vs «Kamera Nəzarətçisi».
    /// </summary>
    [Theory]
    [InlineData("ViewModels/Users/UserManagementViewModel.cs")]
    // Toplu əməliyyat ekranı vəzifə etiketini `AssignablePositions.Label`-dan alır; o da
    // həmin tək mənbəyə bağlıdır (aşağıdakı sətir).
    [InlineData("Services/Employees/AssignablePositions.cs")]
    [InlineData("ViewModels/WhatsNew/WhatsNewViewModel.cs")]
    [InlineData("ViewModels/Positions/PositionManagementViewModel.cs")]
    [InlineData("ViewModels/Digest/ExecutiveDigestConfigViewModel.cs")]
    public void Screens_that_show_roles_use_the_shared_label_source(string relativePath)
    {
        var src = Read(relativePath.Split('/'));
        Assert.Contains("RoleDisplayName.", src, StringComparison.Ordinal);
    }

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
