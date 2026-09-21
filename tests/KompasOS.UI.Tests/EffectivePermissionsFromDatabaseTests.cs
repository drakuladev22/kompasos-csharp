using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
/// «HANSI İSTİFADƏÇİ HANSI BÖLMƏLƏRİ GÖRÜR» — cavab BAZADAN gəlir, koddan yox.
///
/// <para>
/// <b>Nə sınmışdı.</b> Bölmə görünürlüyünün bazisi <see cref="PermissionCatalog.DefaultsByRole"/>
/// idi — KODDAKI sabit rol→flag matrisi. Bazada isə əsl matris
/// (<c>position_permissions</c>) var və operator onu Root panelindən dəyişə bilir.
/// İkisi ayrılan anda proqram bazanı DEYİL, kodu dinləyirdi: operatorun vəzifədən
/// götürdüyü icazə ekranda qalırdı, verdiyi icazə isə görünmürdü. Heç bir yerdə xəta
/// çıxmırdı — yalnız yanlış ekran açılırdı.
/// </para>
///
/// <para>
/// İndi login <c>kompasos.v_effective_permissions</c>-u həmin istifadəçi üçün oxuyur
/// (görünüş vəzifə matrisini və fərdi override-ları onsuz da birləşdirir) və nəticə
/// <see cref="ICurrentActorContext.SetEffectivePermissions"/> ilə sessiyaya qoyulur.
/// </para>
/// </summary>
public class EffectivePermissionsFromDatabaseTests
{
    /// <summary>
    /// Bazadan gələn dəst rol-defoltunu ƏVƏZ EDİR — həm verməkdə, həm götürməkdə.
    ///
    /// <para>
    /// Hər iki istiqamət eyni testdədir, çünki yalnız birini yoxlamaq yarım zəmanətdir:
    /// dəsti «rol-defoltu ilə BİRLƏŞDİRƏN» səhv implementasiya vermə testini keçər,
    /// götürmə testini isə sındırar.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_database_set_replaces_the_code_role_matrix()
    {
        await RunStaAsync(async () =>
        {
            var role = SystemRole.HrAdmin;
            var defaults = PermissionCatalog.DefaultsByRole[role];

            // Rol-defoltunda OLAN bir flag — bazada verilmir, deməli görünməməlidir.
            var removed = defaults.First();
            // Rol-defoltunda OLMAYAN bir flag — bazada verilir, deməli görünməlidir.
            var added = PermissionCatalog.All
                .Select(p => p.Permission)
                .First(p => !defaults.Contains(p));

            var (_, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role,
                new EffectivePermissions(new HashSet<Permission> { added }));

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.True(actor.HasPermission(added), "Bazanın verdiyi icazə görünmür.");
            Assert.False(actor.HasPermission(removed), "Bazanın vermədiyi icazə hələ də görünür.");
        });
    }

    /// <summary>
    /// Baza «heç nə verilməyib» desə, rol-defoltuna QAYIDILMIR.
    ///
    /// <para>
    /// Fallback etsəydik operatorun vəzifədən bütün icazələri götürməsi heç bir nəticə
    /// verməzdi — ən pis növ sükutlu uyğunsuzluq.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_empty_database_set_is_respected_rather_than_falling_back()
    {
        await RunStaAsync(async () =>
        {
            var role = SystemRole.HrAdmin;
            var (_, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role,
                new EffectivePermissions(new HashSet<Permission>()));

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            foreach (var p in PermissionCatalog.DefaultsByRole[role])
                Assert.False(actor.HasPermission(p), $"{p} rol-defoltundan sızdı.");
        });
    }

    /// <summary>
    /// Adapter sualı cavablandırmırsa (<c>null</c>) DAVRANIŞ DƏYİŞMİR — rol-defoltu qalır.
    /// Bu, yalnız-yaddaş qoşquları üçündür; produksiya adapteri <c>null</c> qaytarmır.
    /// </summary>
    [Fact]
    public async Task A_null_answer_keeps_the_previous_role_default_behaviour()
    {
        await RunStaAsync(async () =>
        {
            var role = SystemRole.HrAdmin;
            var (_, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, role, new EffectivePermissions(null));

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.True(actor.IsAuthenticated);
            Assert.True(actor.HasPermission(PermissionCatalog.DefaultsByRole[role].First()));
        });
    }

    /// <summary>
    /// <b>FAIL-CLOSED:</b> sorğu alınmasa sessiya AÇILMIR.
    ///
    /// <para>
    /// Sükutla davam etmək iki pis nəticədən birini verərdi: ya boş dəstlə istifadəçi
    /// səbəbi görünməyən boş proqrama düşərdi, ya da rol-defoltu ilə ondan GERİ ALINMIŞ
    /// bölmələri görərdi. İkincisi «görmək = səlahiyyət» qaydasının pozuntusudur.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Login_is_refused_when_the_effective_set_cannot_be_read()
    {
        await RunStaAsync(async () =>
        {
            var (_, actor, nav, sp) = BuildShell();
            var login = BuildLogin(sp, actor, nav, SystemRole.HrAdmin, new FailingEffectivePermissions());

            await login.SubmitCommand.ExecuteAsync(null);

            Assert.False(actor.IsAuthenticated);
            Assert.NotEqual("admin", nav.CurrentRoute);
        });
    }

    /// <summary>
    /// Çıxışda dəst TƏMİZLƏNİR — növbəti istifadəçi əvvəlkinin icazələrini miras almır.
    /// Paylaşılan mağaza kompüterində bu, birbaşa səlahiyyət sızmasıdır.
    /// </summary>
    [Fact]
    public void Signing_out_clears_the_effective_set()
    {
        var actor = new CurrentActorContext();
        var flag = PermissionCatalog.All[0].Permission;

        actor.SetEffectivePermissions(new HashSet<Permission> { flag });
        actor.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.Seller,
            TenantScope.Create(Guid.NewGuid()), StoreScope.AllStores(TenantScope.Create(Guid.NewGuid())));
        Assert.True(actor.HasPermission(flag));

        actor.SignOut();

        // `SignOut` rolu da sıfırlayır (dev bootstrap davranışı — bax `CurrentActorContext`),
        // ona görə gözlənilən cavab məhz HƏMİN rolun defoltudur. Vacib olan budur: cavab
        // artıq əvvəlki sessiyanın dəstindən DEYİL.
        var afterSignOut = PermissionCatalog.DefaultsByRole[SystemRole.Root];
        Assert.Equal(afterSignOut.Contains(flag), actor.HasPermission(flag));
    }

    /// <summary>
    /// İnterfeys üzvünün defoltu HEÇ NƏ ETMİR (test qoşquları üçün). Produksiya konteksti
    /// onu ÜZƏRİNDƏN YAZMALIDIR — yoxsa bütün bu mexanizm sükutla işləməz qalardı.
    /// </summary>
    [Fact]
    public void The_production_context_really_implements_the_member()
    {
        var method = typeof(CurrentActorContext).GetMethod(
            nameof(ICurrentActorContext.SetEffectivePermissions),
            BindingFlags.Public | BindingFlags.Instance);

        Assert.NotNull(method);
        Assert.Equal(typeof(CurrentActorContext), method!.DeclaringType);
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
        foreach (var route in new[] { "login", "my-day", "admin", "recovery", "leave-verification", "daily-attendance" })
            nav.Register(route, typeof(StubView));

        return (sp.GetRequiredService<ShellViewModel>(), actor, nav, sp);
    }

    private static LoginViewModel BuildLogin(
        IServiceProvider sp, CurrentActorContext actor, NavigationService nav,
        SystemRole role, IPermissionService permissions)
    {
        var auth = new StubAuth(Guid.NewGuid(), role);
        return new LoginViewModel(
            auth, nav, actor, NullLogger<LoginViewModel>.Instance, permissions,
            sp.GetRequiredService<SnackbarMessageQueue>())
        {
            Username = "testuser",
            Password = "test-password",
        };
    }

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

    /// <summary>Fərdi override YOXDUR — yalnız effektiv dəst dəyişir.</summary>
    private sealed class EffectivePermissions : IPermissionService
    {
        private readonly IReadOnlySet<Permission>? _effective;
        public EffectivePermissions(IReadOnlySet<Permission>? effective) => _effective = effective;

        public Task<IReadOnlySet<Permission>?> ListEffectiveAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => Task.FromResult(_effective);
        public Task<PermissionOverrideSet> ListOverridesAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => Task.FromResult(PermissionOverrideSet.Empty);
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>
    /// Override oxusu İŞLƏYİR, effektiv dəst oxusu SINIR — belə login rədd edilməlidir.
    /// Ayrı qoşqu lazımdır: hər ikisi atsaydı test override yolunu yoxlayıb dayanardı və
    /// yeni sorğunun fail-closed olub-olmadığını heç vaxt sübut etməzdi.
    /// </summary>
    private sealed class FailingEffectivePermissions : IPermissionService
    {
        public Task<IReadOnlySet<Permission>?> ListEffectiveAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => throw new InvalidOperationException("Postgres bağlantısı yoxdur.");
        public Task<PermissionOverrideSet> ListOverridesAsync(TenantScope s, Guid u, CancellationToken ct = default)
            => Task.FromResult(PermissionOverrideSet.Empty);
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubAuth : IPasswordAuthenticator
    {
        private readonly Guid _id;
        private readonly SystemRole _role;
        public StubAuth(Guid id, SystemRole role) { _id = id; _role = role; }

        public Task<PasswordLoginResult> LoginAsync(string username, string password, CancellationToken ct = default)
            => Task.FromResult(new PasswordLoginResult(
                PasswordLoginOutcome.Success,
                EmployeeId: _id,
                TenantId: Guid.NewGuid(),
                StoreId: Guid.NewGuid(),
                Role: _role,
                Username: username));

        public Task<PasswordChangeResult> ChangeOwnPasswordAsync(
            string username, string currentPassword, string newPassword, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
