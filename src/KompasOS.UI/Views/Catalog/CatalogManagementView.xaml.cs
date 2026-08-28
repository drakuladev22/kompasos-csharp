using System.Windows.Controls;
using KompasOS.UI.ViewModels.Catalog;

namespace KompasOS.UI.Views.Catalog;

public partial class CatalogManagementView : UserControl
{
    public CatalogManagementView(CatalogManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
