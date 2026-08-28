using System.Windows.Controls;
using KompasOS.UI.ViewModels.Staffing;

namespace KompasOS.UI.Views.Staffing;

public partial class StaffingPatternView : UserControl
{
    public StaffingPatternView(StaffingPatternViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
