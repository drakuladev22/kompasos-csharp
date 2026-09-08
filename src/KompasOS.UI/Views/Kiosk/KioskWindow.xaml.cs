using System.ComponentModel;
using System.Windows;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.Views.Kiosk;

/// <summary>
/// Python `shell/kiosk.py::KioskWindow` C# portu — tam ekran, çərçivəsiz,
/// Ctrl+Shift+Q qısayolu olmadan bağlana bilməyən mağaza kiosk pəncərəsi.
///
/// Content-i <see cref="KioskShellViewModel.CurrentSurface"/> təyin edir:
/// PinPadSurface (default) ↔ EmployeeHomeSurface (uğurlu PIN-dən sonra).
/// </summary>
public partial class KioskWindow : Window
{
    private readonly ILogger<KioskWindow>? _log;
    private bool _allowClose;

    public KioskWindow(KioskShellViewModel vm, ILogger<KioskWindow>? log = null)
    {
        InitializeComponent();
        DataContext = vm;
        _log = log;
        vm.ExitRequested += (_, _) => AllowCloseAndClose();
    }

    /// <summary>
    /// Ctrl+Shift+Q → təsdiq dialoqu → təsdiqlənsə bağlan.
    /// Hazırda təsdiq sadədir; production-də DualControl PIN handshake əlavə edilə bilər.
    /// </summary>
    public void AllowCloseAndClose()
    {
        var ok = KompasDialog.Show(
            this,
            "Kiosk rejimini bağlamaq istədiyinizə əminsinizmi?\nBu əməliyyat mağaza menecerinin qərarıdır.",
            "Kiosk-dan çıxış",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;
        _log?.LogInformation("KIOSK_EXIT_CONFIRMED");
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            base.OnClosing(e);
            return;
        }
        // Təsadüfi Alt+F4 kiosk terminalını söndürməməlidir.
        _log?.LogWarning("KIOSK_CLOSE_BLOCKED");
        e.Cancel = true;
    }
}
