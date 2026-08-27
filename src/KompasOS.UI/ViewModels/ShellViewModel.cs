using System.Collections.ObjectModel;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Ana pəncərənin ViewModel-i: sidebar nav-i, aktiv view, tema göstəricisi.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly INavigationService _nav;

    [ObservableProperty] private UserControl? _currentView;
    [ObservableProperty] private string? _currentRoute;
    [ObservableProperty] private bool _isSidebarExpanded = true;

    public ObservableCollection<NavItem> NavItems { get; } = new()
    {
        new NavItem("login", "Giriş", "Login"),
        new NavItem("kiosk", "İşçi Ekranı", "AccountCircleOutline"),
        new NavItem("admin", "Admin Panel", "ViewDashboardOutline"),
        new NavItem("analytics", "Analitika", "ChartBar"),
        new NavItem("root", "Root Control", "Cog"),
        new NavItem("recovery", "Bərpa", "LifebuoyRing"),
    };

    public ShellViewModel(INavigationService nav)
    {
        _nav = nav;
        _nav.Navigated += (_, _) =>
        {
            CurrentView = _nav.CurrentView;
            CurrentRoute = _nav.CurrentRoute;
        };
    }

    [RelayCommand]
    private void Navigate(string route) => _nav.NavigateTo(route);

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;
}

public sealed record NavItem(string Route, string TitleAz, string IconKind);
