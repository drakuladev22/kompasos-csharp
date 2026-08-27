using System;
using System.Collections.Generic;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Services;

public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _sp;
    private readonly Dictionary<string, Type> _routes = new(StringComparer.OrdinalIgnoreCase);

    public NavigationService(IServiceProvider sp) => _sp = sp;

    public UserControl? CurrentView { get; private set; }
    public string? CurrentRoute { get; private set; }

    public event EventHandler? Navigated;

    /// <summary>Route adı → view tipi. App.xaml.cs-də startup zamanı qeydiyyat.</summary>
    public void Register(string route, Type viewType) => _routes[route] = viewType;

    public void NavigateTo<TView>() where TView : UserControl
    {
        var view = _sp.GetRequiredService<TView>();
        SetCurrent(view, typeof(TView).Name);
    }

    public void NavigateTo(string route)
    {
        if (!_routes.TryGetValue(route, out var type))
            throw new InvalidOperationException($"Naməlum route: {route}");
        var view = (UserControl)_sp.GetRequiredService(type);
        SetCurrent(view, route);
    }

    private void SetCurrent(UserControl view, string route)
    {
        CurrentView = view;
        CurrentRoute = route;
        Navigated?.Invoke(this, EventArgs.Empty);
    }
}
