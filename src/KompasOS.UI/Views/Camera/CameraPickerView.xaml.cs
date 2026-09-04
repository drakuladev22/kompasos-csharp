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
        // `RefreshAsync` tam guard-lıdır (try/catch/finally) — `async void` handler-i
        // çökdürən istisna sızmır, ona görə burada gözləmirik.
        Loaded += (_, _) => _ = _vm.RefreshAsync();
        // View destroy olunanda preview manager-in native handle-ları buraxılmalıdır
        // (Python-era use-after-free bug-ının qarşısı — bax CameraManager.cs).
        // Söndürmə BAŞLADILIR, GÖZLƏNİLMİR: `Unloaded` UI thread-də işləyir və nəticəni
        // burada gözləmək bütün tətbiqi dondururdu (K-09).
        Unloaded += (_, _) => _vm.BeginShutdown();
    }
}
