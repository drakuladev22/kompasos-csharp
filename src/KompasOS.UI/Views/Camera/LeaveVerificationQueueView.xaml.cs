using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Camera;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Camera;

public partial class LeaveVerificationQueueView : UserControl
{
    public LeaveVerificationQueueView(LeaveVerificationQueueViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // Növbə ekran açılan an yüklənir — operatorun əlavə klik etməsinə ehtiyac yoxdur
        // (işçi gözləyir). `CameraPickerView` ilə eyni naxış.
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
