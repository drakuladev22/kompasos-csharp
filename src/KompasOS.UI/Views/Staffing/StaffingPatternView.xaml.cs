using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Staffing;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Staffing;

public partial class StaffingPatternView : UserControl
{
    public StaffingPatternView(StaffingPatternViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
