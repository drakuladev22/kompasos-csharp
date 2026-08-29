using System.Collections.ObjectModel;
using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Faza 8 smoke: 6 Haulix komponentini birgə göstərir — AppHeader/AppSidebar/AppStatusBar
/// + StatusBadge/TrendBadge/CountBadge. Sidebar-da qeydiyyatı YOXDUR (yalnız
/// `haulix-demo` route). Sidebar-a demo üçün ShellViewModel.NavItem tipində bir neçə
/// nümunə element beslənir.
/// </summary>
public partial class HaulixDemoView : UserControl
{
    public HaulixDemoView()
    {
        InitializeComponent();
        Sidebar.Items = new ObservableCollection<NavItem>
        {
            new("dashboard", "İdarə paneli", "ViewDashboardOutline"),
            new("employees", "İşçilər", "AccountGroupOutline"),
            new("fines-review", "Cərimə İcmalı", "CashMultiple"),
            new("audit", "Audit Log", "HistoryOutline"),
            new("root", "Root Control", "Cog"),
        };
    }
}
