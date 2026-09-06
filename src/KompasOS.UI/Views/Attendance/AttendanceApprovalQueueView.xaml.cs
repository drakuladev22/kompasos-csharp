using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Attendance;

namespace KompasOS.UI.Views.Attendance;

public partial class AttendanceApprovalQueueView : UserControl
{
    public AttendanceApprovalQueueView(AttendanceApprovalQueueViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // Növbə ekran açılan an yüklənir — işçi gözləyir, operatorun əlavə klikinə ehtiyac
        // yoxdur. `LoadWhenAttached` (Y-65) `Loaded += async` naxışını əvəz edir: async
        // lambda `async void`-ə çevrilir və istisnanı sükutla udur.
        // `LeaveVerificationQueueView` ilə eyni naxış.
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
