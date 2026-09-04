using System;
using KompasOS.UI.ViewModels;
using KompasOS.UI.Views.Kiosk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

public sealed class KioskLauncher : IKioskLauncher
{
    private readonly IServiceProvider _sp;
    public KioskLauncher(IServiceProvider sp) { _sp = sp; }

    public void StartKiosk()
    {
        // Hər başlatmada yeni instans — köhnə state (aktiv işçi, kart data) sızmasın
        var vm = _sp.GetRequiredService<KioskShellViewModel>();
        var kiosk = new KioskWindow(vm, _sp.GetService(typeof(ILogger<KioskWindow>)) as ILogger<KioskWindow>);
        vm.StartOnPinPad();
        kiosk.Show();
    }
}
