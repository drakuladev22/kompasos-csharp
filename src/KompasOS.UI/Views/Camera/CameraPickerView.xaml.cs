using System.Windows.Controls;
using KompasOS.UI.ViewModels.Camera;

namespace KompasOS.UI.Views.Camera;

public partial class CameraPickerView : UserControl
{
    private readonly CameraPickerViewModel _vm;

    public CameraPickerView(CameraPickerViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += async (_, _) => await _vm.RefreshAsync();
        // View destroy olunanda preview manager-in native handle-ları buraxılmalıdır
        // (Python-era use-after-free bug-ının qarşısı — bax CameraManager.cs).
        Unloaded += (_, _) => _vm.Dispose();
    }
}
