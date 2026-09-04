using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Catalog;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Catalog;

public partial class CatalogManagementView : UserControl
{
    public CatalogManagementView(CatalogManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
