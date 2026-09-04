using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Fines;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Fines;

public partial class FineManagementView : UserControl
{
    public FineManagementView(FineManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
