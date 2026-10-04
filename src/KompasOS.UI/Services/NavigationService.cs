using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Services;

public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _sp;
    private readonly ICurrentActorContext _actor;
    private readonly SnackbarMessageQueue? _snackbar;

    private sealed record RouteEntry(Type ViewType, RouteAccessPolicy Policy);
    private readonly Dictionary<string, RouteEntry> _routes = new(StringComparer.OrdinalIgnoreCase);

    // Auth-dan əvvəl açıq olan route-lar. Bu default siyahı Register(route, policy) çağırışları
    // ilə override edilə bilər — RouteAccessPolicy.PreAuth ilə hər route pre-auth edilə bilir.
    private static readonly HashSet<string> DefaultPreAuthRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "login", "recovery", "coming-soon", "error", "onboarding"
    };

    public NavigationService(IServiceProvider sp, ICurrentActorContext actor, SnackbarMessageQueue? snackbar = null)
    {
        _sp = sp;
        _actor = actor;
        _snackbar = snackbar;
        _actor.AuthChanged += OnAuthChanged;
    }

    public UserControl? CurrentView { get; private set; }
    public string? CurrentRoute { get; private set; }
    public event EventHandler? Navigated;

    /// <summary>
    /// Açıq sessiya varkən giriş formuna keçid cəhdi bloklandı.
    /// <para>
    /// Sükutla udulmur: bu, çağıranın qüsurudur və jurnalda görünməlidir. Hadisə kimi
    /// verilir ki, <c>NavigationService</c>-in <c>ILogger</c> asılılığı yaranmasın —
    /// sinif hazırda yalnız DI konteyneri, aktor və snackbar bilir.
    /// </para>
    /// </summary>
    public event EventHandler<string>? LoginWhileAuthenticatedBlocked;

    public void Register(string route, Type viewType)
    {
        var policy = DefaultPreAuthRoutes.Contains(route)
            ? RouteAccessPolicy.PreAuth
            : RouteAccessPolicy.AuthenticatedOnly;
        _routes[route] = new RouteEntry(viewType, policy);
    }

    public void Register(string route, Type viewType, RouteAccessPolicy policy)
        => _routes[route] = new RouteEntry(viewType, policy);

    public void NavigateTo<TView>() where TView : UserControl
    {
        // Senior review #21 fix: tip-ilə naviqasiya guard bypass idi — indi
        // qeydiyyatlı route-lardan tip-ə uyğun olanı tapır və eyni auth guard-a düşür.
        var target = typeof(TView);
        foreach (var kv in _routes)
        {
            if (kv.Value.ViewType == target)
            {
                NavigateTo(kv.Key);
                return;
            }
        }
        // Route qeydiyyatı olmayan developer-triggered tip (məs. test view) — auth guard tələb et.
        if (!_actor.IsAuthenticated)
        {
            _snackbar?.Enqueue("Bu funksiyaya baxmaq üçün əvvəlcə daxil olun");
            RedirectToLogin();
            return;
        }
        var view = _sp.GetRequiredService<TView>();
        SetCurrent(view, target.Name);
    }

    /// <summary>
    /// Giriş formu yalnız sessiya YOXKƏN mənalıdır.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>login</c> marşrutu <see cref="RouteAccessPolicy.PreAuth"/>-dur və
    /// <see cref="CanAccess"/> pre-auth marşrutlara ŞƏRTSİZ icazə verirdi — yəni artıq daxil
    /// olmuş istifadəçi üçün də. Nəticə: header və yan menyu açıq qalır (<c>IsShellVisible</c>
    /// <c>true</c>-dur), mərkəzdəki <c>ContentControl</c>-da isə yenidən GİRİŞ FORMU görünür.
    /// İstifadəçi «daxil oldum, panellər açıldı, amma login ekranı hələ də durur» görür.
    /// </para>
    /// <para>
    /// Bir neçə yol buraya aparırdı (şirkət dəyişəndə ekranın yenidən yüklənməsi, lisenziya
    /// blokunun açılması). Hər çağıranı ayrıca düzəltmək kifayət deyil — növbəti yeni çağırış
    /// eyni tələyə düşərdi. Ona görə qapı BURADA, tək nöqtədə qoyulur.
    /// </para>
    /// <para>
    /// Çıxış axınları təsirlənmir: onların hamısı əvvəl <c>SignOut()</c> çağırır, yəni bu
    /// nöqtəyə çatanda sessiya artıq yoxdur.
    /// </para>
    /// </summary>
    private static bool IsPreAuthOnlyRoute(string route) =>
        string.Equals(route, "login", StringComparison.OrdinalIgnoreCase);

    public void NavigateTo(string route)
    {
        if (!_routes.TryGetValue(route, out var entry))
            throw new InvalidOperationException($"Naməlum route: {route}");

        if (IsPreAuthOnlyRoute(route) && _actor.IsAuthenticated)
        {
            // Cari ekran OLDUĞU KİMİ qalır — giriş formunu açıq sessiyanın üstündə
            // göstərmək istifadəçini proqramın sınıq olduğuna inandırır.
            LoginWhileAuthenticatedBlocked?.Invoke(this, route);
            return;
        }

        var check = CanAccess(entry.Policy);
        if (!check.Allowed)
        {
            _snackbar?.Enqueue(check.Reason);
            if (!_actor.IsAuthenticated) RedirectToLogin();
            return;
        }

        var view = (UserControl)_sp.GetRequiredService(entry.ViewType);
        SetCurrent(view, route);
    }

    public bool IsRouteVisible(string route)
        => _routes.TryGetValue(route, out var entry) && CanAccess(entry.Policy).Allowed;

    public IReadOnlyList<string> VisibleRoutes()
        => _routes.Where(kv => CanAccess(kv.Value.Policy).Allowed).Select(kv => kv.Key).ToList();

    private (bool Allowed, string Reason) CanAccess(RouteAccessPolicy policy)
    {
        if (policy.PreAuthAllowed) return (true, string.Empty);
        if (!_actor.IsAuthenticated)
            return (false, "Bu funksiyaya baxmaq üçün əvvəlcə daxil olun");

        // Filial əhatəsi qapısı rol/icazədən ƏVVƏL və onlardan ASILI DEYİL (AND) — bax
        // `RouteAccessPolicy.RequiresAllStores`.
        if (policy.RequiresAllStores && _actor.CurrentStoreScope.Category != StoreScopeCategory.AllStores)
            return (false, "Bu bölmə bütün filialları görən rollar üçündür");

        // Rol qapısı
        if (policy.AllowedRoles is { Count: > 0 } roles && !roles.Contains(_actor.ActorRole))
        {
            // İcazə qapısı da varsa yoxla — ya rol, ya icazə (OR)
            if (policy.AnyOfPermissions is { Count: > 0 } perms && perms.Any(HasPermission))
                return (true, string.Empty);
            return (false, "Bu bölmə üçün səlahiyyətiniz yoxdur");
        }

        // Rol yoxdur, yalnız icazə
        if (policy.AnyOfPermissions is { Count: > 0 } perms2 && !perms2.Any(HasPermission))
            return (false, "Bu bölmə üçün səlahiyyətiniz yoxdur");

        return (true, string.Empty);
    }

    /// <summary>
    /// Senior review #20 fix: `ICurrentActorContext.HasPermission` fərdi grant/revoke-u
    /// nəzərə alır (DENY qazanır). Bu qat NavigationService-in bilməli olduğu yeganə API-dir.
    /// </summary>
    private bool HasPermission(Permission perm) => _actor.HasPermission(perm);

    private void OnAuthChanged(object? sender, EventArgs e)
    {
        if (_actor.IsAuthenticated) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) RedirectToLogin();
        else dispatcher.BeginInvoke(new Action(RedirectToLogin));
    }

    private void RedirectToLogin()
    {
        if (!_routes.TryGetValue("login", out var entry)) return;
        var view = (UserControl)_sp.GetRequiredService(entry.ViewType);
        SetCurrent(view, "login");
    }

    private void SetCurrent(UserControl view, string route)
    {
        CurrentView = view;
        CurrentRoute = route;
        Navigated?.Invoke(this, EventArgs.Empty);
    }
}
