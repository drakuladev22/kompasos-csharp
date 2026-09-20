using System;
using System.ComponentModel;
using System.Windows;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.Views.Kiosk;

/// <summary>
/// Python `shell/kiosk.py::KioskWindow` C# portu — mağaza kiosk pəncərəsi.
///
/// Content-i <see cref="KioskShellViewModel.CurrentSurface"/> təyin edir:
/// PinPadSurface (default) ↔ EmployeeHomeSurface (uğurlu PIN-dən sonra).
///
/// <para>
/// <b>Pəncərə davranışı <see cref="KioskChrome"/>-dan gəlir</b>, XAML-dən yox — bax
/// həmin tipin şərhi. Qısası: terminal rejimi (<c>--kiosk</c>) çərçivəsizdir və
/// bağlanmanı bloklayır, proqramın içindən açılan kiosk isə adi pəncərədir. Heç bir
/// rejimdə <c>Topmost</c> təyin edilmir və taskbar düyməsi HƏMİŞƏ qalır, yoxsa
/// əməliyyat sistemi əlçatmaz olur.
/// </para>
/// </summary>
public partial class KioskWindow : Window
{
    private readonly ILogger<KioskWindow>? _log;
    private readonly KioskChrome _chrome;
    private bool _allowClose;

    public KioskWindow(KioskShellViewModel vm, KioskChrome chrome, ILogger<KioskWindow>? log = null)
    {
        InitializeComponent();
        DataContext = vm;
        _log = log;
        _chrome = chrome ?? throw new ArgumentNullException(nameof(chrome));

        WindowStyle = _chrome.WindowStyle;
        ResizeMode = _chrome.ResizeMode;
        ShowInTaskbar = _chrome.ShowInTaskbar;

        vm.ExitRequested += (_, _) => AllowCloseAndClose();
    }

    /// <summary>
    /// Ctrl+Shift+Q → təsdiq dialoqu → təsdiqlənsə bağlan. Hər iki rejimdə işləyir:
    /// terminalda bu YEGANƏ çıxış yoludur, adi pəncərədə isə «×» ilə bərabər alternativ.
    /// </summary>
    public void AllowCloseAndClose()
    {
        if (!ConfirmExit()) return;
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

        if (_chrome.BlockClose)
        {
            // Mağaza terminalı: təsadüfi Alt+F4 terminalı söndürməməlidir.
            _log?.LogWarning("KIOSK_CLOSE_BLOCKED");
            e.Cancel = true;
            return;
        }

        // Proqramın içindən açılmış kiosk: bağlanma BLOKLANMIR — admin öz pəncərəsini
        // adi yolla bağlaya bilməlidir. Təsdiq soruşulur ki, davam edən işçi axını
        // (PIN, fasilə) təsadüfi «×» ilə itməsin; «Bəli» isə dərhal bağlayır.
        if (!ConfirmExit())
        {
            e.Cancel = true;
            return;
        }

        _log?.LogInformation("KIOSK_EXIT_CONFIRMED");
        _allowClose = true;
        base.OnClosing(e);
    }

    private bool ConfirmExit()
        => KompasDialog.Show(
            this,
            "Kiosk rejimini bağlamaq istədiyinizə əminsinizmi?\nBu əməliyyat mağaza menecerinin qərarıdır.",
            "Kiosk-dan çıxış",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
}
