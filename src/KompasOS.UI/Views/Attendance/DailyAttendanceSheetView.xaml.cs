using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Attendance;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Attendance;

public partial class DailyAttendanceSheetView : UserControl
{
    public DailyAttendanceSheetView(DailyAttendanceSheetViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // Tabel ekran açılan an yüklənir — menecerin gündəlik ilk işidir, əlavə klik
        // gözlətmək mənasızdır. `LeaveVerificationQueueView` ilə eyni naxış.
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
