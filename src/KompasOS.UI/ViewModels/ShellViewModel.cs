using System.Collections.ObjectModel;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Ana pəncərənin ViewModel-i: sidebar nav-i, aktiv view, tema göstəricisi.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly INavigationService _nav;
    private readonly ICurrentActorContext _actor;

    [ObservableProperty] private UserControl? _currentView;
    [ObservableProperty] private string? _currentRoute;
    [ObservableProperty] private bool _isSidebarExpanded = true;

    public ObservableCollection<NavItem> NavItems { get; } = new();

    public ShellViewModel(INavigationService nav, ICurrentActorContext actor)
    {
        _nav = nav;
        _actor = actor;
        _nav.Navigated += (_, _) =>
        {
            CurrentView = _nav.CurrentView;
            CurrentRoute = _nav.CurrentRoute;
        };
        RefreshNavItems();
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏTİN OLMASI»: icazəsi olmayan menyu elementi göz qabağında BOZ
    /// deyil, tamamilə əlavə olunmur. Real admin-tier login qoşulanda (hazırda
    /// <see cref="ICurrentActorContext"/> placeholder-dır — bax RootControlViewModel-dəki
    /// eyni qeyd) bu metod login/logout-dan sonra yenidən çağırılmalıdır.
    /// </summary>
    public void RefreshNavItems()
    {
        NavItems.Clear();
        NavItems.Add(new NavItem("login", "Giriş", "Login"));
        NavItems.Add(new NavItem("kiosk", "İşçi Ekranı", "AccountCircleOutline"));
        NavItems.Add(new NavItem("admin", "Admin Panel", "ViewDashboardOutline"));

        var defaults = PermissionCatalog.DefaultsByRole[_actor.ActorRole];
        if (defaults.Contains(Permission.CanManageEmployees))
            NavItems.Add(new NavItem("employees", "İşçilər", "AccountGroupOutline"));
        if (defaults.Contains(Permission.CanPublishFines))
            NavItems.Add(new NavItem("fines-review", "Cərimə İcmalı", "CashMultiple"));

        NavItems.Add(new NavItem("analytics", "Analitika", "ChartBar"));
        NavItems.Add(new NavItem("root", "Root Control", "Cog"));
        NavItems.Add(new NavItem("recovery", "Bərpa", "Lifebuoy"));
    }

    [RelayCommand]
    private void Navigate(string route) => _nav.NavigateTo(route);

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;
}

public sealed record NavItem(string Route, string TitleAz, string IconKind);
