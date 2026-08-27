using System;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Services;

public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _sp;

    public NavigationService(IServiceProvider sp) => _sp = sp;

    public UserControl? CurrentView { get; private set; }

    public event EventHandler? Navigated;

    public void NavigateTo<TView>() where TView : UserControl
    {
        var view = _sp.GetRequiredService<TView>();
        CurrentView = view;
        Navigated?.Invoke(this, EventArgs.Empty);
    }
}
