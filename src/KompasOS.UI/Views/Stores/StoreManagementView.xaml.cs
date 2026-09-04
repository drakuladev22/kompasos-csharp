using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Stores;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Stores;

public partial class StoreManagementView : UserControl
{
    public StoreManagementView(StoreManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // Reyestr ekran açılan an yüklənir — `DailyAttendanceSheetView` ilə eyni naxış.
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
