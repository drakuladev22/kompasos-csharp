using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Services;

public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _sp;
    private readonly ICurrentActorContext _actor;
    private readonly SnackbarMessageQueue? _snackbar;
    private readonly Dictionary<string, Type> _routes = new(StringComparer.OrdinalIgnoreCase);

    // Auth-dan əvvəl açıq olan yeganə route-lar. LoginView, RecoveryView, ComingSoon və
    // ErrorView. Digər hər şey silently login-ə yönlənir.
    private static readonly HashSet<string> PreAuthRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "login", "recovery", "coming-soon", "error"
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

    /// <summary>Route adı → view tipi. App.xaml.cs-də startup zamanı qeydiyyat.</summary>
    public void Register(string route, Type viewType) => _routes[route] = viewType;

    public void NavigateTo<TView>() where TView : UserControl
    {
        // Tip-ilə naviqasiya adətən developer-triggered — auth guard-a düşmür.
        var view = _sp.GetRequiredService<TView>();
        SetCurrent(view, typeof(TView).Name);
    }

    public void NavigateTo(string route)
    {
        if (!_actor.IsAuthenticated && !PreAuthRoutes.Contains(route))
        {
            _snackbar?.Enqueue("Bu funksiyaya baxmaq üçün əvvəlcə daxil olun");
            RedirectToLogin();
            return;
        }

        if (!_routes.TryGetValue(route, out var type))
            throw new InvalidOperationException($"Naməlum route: {route}");
        var view = (UserControl)_sp.GetRequiredService(type);
        SetCurrent(view, route);
    }

    private void OnAuthChanged(object? sender, EventArgs e)
    {
        // Sign-out olanda avtomatik login-ə. UI thread-ə marshaling — abunə fon thread-dən
        // gələ bilər (SetAuthenticatedActor test-də başqa thread-dən çağırıla bilər).
        if (_actor.IsAuthenticated) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) RedirectToLogin();
        else dispatcher.BeginInvoke(new Action(RedirectToLogin));
    }

    private void RedirectToLogin()
    {
        if (!_routes.TryGetValue("login", out var type)) return;
        var view = (UserControl)_sp.GetRequiredService(type);
        SetCurrent(view, "login");
    }

    private void SetCurrent(UserControl view, string route)
    {
        CurrentView = view;
        CurrentRoute = route;
        Navigated?.Invoke(this, EventArgs.Empty);
    }
}
