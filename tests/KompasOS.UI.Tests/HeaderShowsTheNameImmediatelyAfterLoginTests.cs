using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// BAŞLIQDAKI AD LOGİN ANINDA GÖRÜNÜR — <c>employees</c> sorğusu gözlənmir.
///
/// <para>
/// <b>Nə sınmışdı (sahib bildirdi, 2026-09-22).</b> «Giriş edən kimi sağ yuxarıdakı
/// profil sekmesində şəklim, adım görsənmir; section dəyişəndən sonra düzəlir.»
/// Düzəldən bölmə dəyişməsi DEYİLDİ — keçən vaxt idi: başlıq adı ayrıca
/// <c>IEmployeeRepository.GetByIdAsync</c> sorğusu ilə oxuyurdu.
/// </para>
///
/// <para>
/// <b>Ölçüldü (canlı baza, 2026-09-22):</b> tək sorğu <b>297 ms</b>; login anındakı
/// yüklə paralel 12 sorğuda ən gec <b>2.5 s</b>; ilk bağlantı <b>3 s</b>. Yəni başlıq
/// saniyələrlə boş qalırdı, halbuki ad login cavabında (<c>PasswordLoginResult.FullName</c>)
/// ARTIQ vardı.
/// </para>
///
/// <para>
/// <b>Niyə qoşqu «asılan» repozitoriyadır:</b> sürət ölçüsü CI-də davamsızdır. Sorğu HEÇ
/// VAXT qayıtmasa da adın görünməsi isə birmənalı sübutdur — «gözləmirik» ifadəsinin
/// yeganə dəqiq testi budur.
/// </para>
/// </summary>
public class HeaderShowsTheNameImmediatelyAfterLoginTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void The_name_is_on_screen_before_the_employee_query_returns() => Sta.Run(() =>
    {
        var actor = new CurrentActorContext();
        var shell = BuildShell(actor, new NeverReturningEmployees());

        SignIn(actor, "Murad Bayramov");

        Assert.Equal("Murad Bayramov", shell.ActorDisplayName);
    });

    /// <summary>
    /// Avatar hərfləri də addan gəlir — şəkil hələ yoxdur, lakin «MB» dərhal görünür.
    /// </summary>
    [Fact]
    public void The_avatar_falls_back_to_the_name_not_to_the_role() => Sta.Run(() =>
    {
        var actor = new CurrentActorContext();
        var shell = BuildShell(actor, new NeverReturningEmployees());

        SignIn(actor, "Murad Bayramov");

        Assert.Equal("Murad Bayramov", shell.ActorInitials);
    });

    /// <summary>
    /// ÇIXIŞDA TƏMİZLƏNİR. Qalsaydı, paylaşılan kompüterdə növbəti adam giriş ekranında
    /// əvvəlkinin adını görərdi.
    /// </summary>
    [Fact]
    public void Signing_out_clears_the_name() => Sta.Run(() =>
    {
        var actor = new CurrentActorContext();
        var shell = BuildShell(actor, new NeverReturningEmployees());
        SignIn(actor, "Murad Bayramov");

        actor.SignOut();

        Assert.Equal(string.Empty, shell.ActorDisplayName);
        Assert.Equal(string.Empty, actor.ActorDisplayName);
    });

    /// <summary>
    /// Login adı vermirsə (köhnə adapter, boş sahə) başlıq SINMIR — rol hərflərinə düşür.
    /// </summary>
    [Fact]
    public void A_missing_name_falls_back_to_the_role_initials() => Sta.Run(() =>
    {
        var actor = new CurrentActorContext();
        var shell = BuildShell(actor, new NeverReturningEmployees());

        SignIn(actor, name: null);

        Assert.Equal(string.Empty, shell.ActorDisplayName);
        Assert.False(string.IsNullOrWhiteSpace(shell.ActorInitials));
    });

    private static void SignIn(CurrentActorContext actor, string? name)
    {
#pragma warning disable CS0618 // test scope-u
        var scope = TenantScope.ForTests(Tenant);
#pragma warning restore CS0618
        actor.ActorDisplayName = name ?? string.Empty;
        actor.SetAuthenticatedActor(Actor, SystemRole.Ceo, scope, StoreScope.AllStores(scope));
    }

    private static ShellViewModel BuildShell(ICurrentActorContext actor, IEmployeeRepository employees)
        => new(new StubNavigation(), actor, new SnackbarMessageQueue(TimeSpan.FromSeconds(1)),
               sessions: null, license: null, employees: employees);

    /// <summary>Sorğu heç vaxt bitmir — «gözləmirik» iddiasının yeganə dəqiq qoşqusu.</summary>
    private sealed class NeverReturningEmployees : IEmployeeRepository
    {
        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default)
            => new TaskCompletionSource<Employee?>().Task;

        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken cancellationToken = default)
            => new TaskCompletionSource<Employee?>().Task;

        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default)
            => new TaskCompletionSource<IReadOnlyList<Employee>>().Task;

        public Task SaveAsync(Employee employee, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash,
            int pepperVersion, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(
            Guid employeeId, CancellationToken cancellationToken = default)
            => Task.FromResult<(string?, int)>((null, 0));
    }

    private sealed class StubNavigation : INavigationService
    {
        public UserControl? CurrentView => null;
        public string? CurrentRoute => null;
        public event EventHandler? Navigated { add { } remove { } }
        public void Register(string route, Type viewType) { }
        public void Register(string route, Type viewType, RouteAccessPolicy policy) { }
        public void NavigateTo<TView>() where TView : UserControl { }
        public void NavigateTo(string route) { }
        public bool IsRouteVisible(string route) => true;
        public IReadOnlyList<string> VisibleRoutes() => Array.Empty<string>();
    }
}
