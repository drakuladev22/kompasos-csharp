using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Licensing;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «LİSENZİYA AKTİV DEYİL» EKRANINDA PROQRAMIN İÇİ GÖRÜNMÜR.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ShellViewModel.IsShellVisible</c> yalnız autentifikasiya və
/// kiosk kilidini nəzərə alırdı. Lisenziya bloklananda naviqasiya <c>license-blocked</c>
/// marşrutuna keçirdi, LAKİN həmin ekran shell-in MƏRKƏZİNDƏKİ <c>ContentControl</c>-dur —
/// header, yan menyu, status sətri və şirkət seçicisi yerində qalırdı. Yəni bağlı ekranda
/// istifadəçi hələ də bölmələrin siyahısını, öz rolunu və şirkət adını görürdü.
/// </para>
///
/// <para>
/// Bu, təhlükəsizlik qapısı deyil — həqiqi qapı serverdədir. Lakin «görmək = səlahiyyət»
/// qaydasına görə bağlı ekran BAĞLI görünməlidir.
/// </para>
/// </summary>
public sealed class LicenseBlockedHidesShellTests
{
    /// <summary>Lisenziya blokludursa shell GİZLİDİR və menyu BOŞdur.</summary>
    [Fact]
    public void A_blocked_license_hides_the_shell_entirely() => Sta.Run(() =>
    {
        var gate = new FakeGate { IsBlocked = true };
        var (shell, actor) = BuildShell(gate);

        Authenticate(actor, SystemRole.Ceo);

        Assert.True(shell.IsLicenseBlocked);
        Assert.False(shell.IsShellVisible);
        Assert.Empty(shell.NavItems);
    });

    /// <summary>
    /// Lisenziya aktivdirsə davranış DƏYİŞMİR — CEO shell-i və menyusunu görür.
    /// Bu test düzəlişin çox geniş tutmadığını sübut edir.
    /// </summary>
    [Fact]
    public void An_active_license_leaves_the_shell_untouched() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell(new FakeGate { IsBlocked = false });

        Authenticate(actor, SystemRole.Ceo);

        Assert.False(shell.IsLicenseBlocked);
        Assert.True(shell.IsShellVisible);
        Assert.NotEmpty(shell.NavItems);
    });

    /// <summary>
    /// Blok İŞ VAXTI qoşulanda shell dərhal gizlənir — istifadəçi artıq daxil olmuş
    /// vəziyyətdə ola bilər, yəni yalnız başlanğıcdakı vəziyyəti oxumaq kifayət etmir.
    /// </summary>
    [Fact]
    public void Blocking_mid_session_hides_the_shell_immediately() => Sta.Run(() =>
    {
        var gate = new FakeGate { IsBlocked = false };
        var (shell, actor) = BuildShell(gate);
        Authenticate(actor, SystemRole.Ceo);
        Assert.True(shell.IsShellVisible);

        gate.Block();

        Assert.False(shell.IsShellVisible);
        Assert.Empty(shell.NavItems);
    });

    /// <summary>
    /// Blok AÇILANDA shell geri qayıdır — əks halda lisenziya bərpa olunsa da istifadəçi
    /// boş pəncərədə qalardı.
    /// </summary>
    [Fact]
    public void Releasing_the_block_restores_the_shell() => Sta.Run(() =>
    {
        var gate = new FakeGate { IsBlocked = true };
        var (shell, actor) = BuildShell(gate);
        Authenticate(actor, SystemRole.Ceo);
        Assert.False(shell.IsShellVisible);

        gate.Release();

        Assert.True(shell.IsShellVisible);
        Assert.NotEmpty(shell.NavItems);
    });

    /// <summary>
    /// Lisenziya qapısı DI-da yoxdursa (test qoşquları, lisenziya tətbiq olunmayan
    /// quraşdırma) shell mövcud qaydalarla işləyir — asılılıq opsionaldır.
    /// </summary>
    [Fact]
    public void Without_a_license_gate_the_shell_behaves_as_before() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell(license: null);

        Authenticate(actor, SystemRole.Ceo);

        Assert.False(shell.IsLicenseBlocked);
        Assert.True(shell.IsShellVisible);
    });

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static void Authenticate(CurrentActorContext actor, SystemRole role)
    {
#pragma warning disable CS0618 // test scope-u
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618
    }

    private static (ShellViewModel shell, CurrentActorContext actor) BuildShell(ILicenseGate? license)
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
        if (license is not null) services.AddSingleton(license);
        services.AddSingleton<ShellViewModel>();

        var sp = services.BuildServiceProvider();
        return (sp.GetRequiredService<ShellViewModel>(), actor);
    }

    private sealed class FakeGate : ILicenseGate
    {
        public LicenseStatus? Current => null;
        public bool IsBlocked { get; set; }
        public string StatusText => IsBlocked ? "Lisenziya aktiv deyil" : "Aktiv";
        public event EventHandler? Changed;

        public void Block() { IsBlocked = true; Changed?.Invoke(this, EventArgs.Empty); }
        public void Release() { IsBlocked = false; Changed?.Invoke(this, EventArgs.Empty); }

        public Task RefreshAsync(CancellationToken ct = default, bool force = false) => Task.CompletedTask;
    }

    private sealed class StubView : UserControl { }
}
