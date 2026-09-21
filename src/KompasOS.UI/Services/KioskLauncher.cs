using System;
using KompasOS.UI.ViewModels;
using KompasOS.UI.Views.Kiosk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

public sealed class KioskLauncher : IKioskLauncher
{
    private readonly IServiceProvider _sp;
    private readonly KioskChromeMode _mode;

    /// <summary>
    /// Rejim prosesin öz əmr sətrindən oxunur (<c>--kiosk</c>). DI-a ayrıca dəyər kimi
    /// yazılmır, çünki bu, xidmət qrafının deyil, PROSESİN xüsusiyyətidir: iş vaxtı
    /// dəyişmir və konteynerə `string[] args` daşımaq üçün səbəb yoxdur.
    /// <c>Environment.GetCommandLineArgs()</c> `App.OnStartup`-dakı <c>e.Args</c> ilə
    /// eyni mənbədir (fərq yalnız [0]-dakı .exe yoludur — axtarış ona toxunmur).
    /// </summary>
    public KioskLauncher(IServiceProvider sp)
        : this(sp, KioskChrome.ModeFromArgs(Environment.GetCommandLineArgs()))
    {
    }

    /// <summary>Test seam — rejimi birbaşa verir.</summary>
    internal KioskLauncher(IServiceProvider sp, KioskChromeMode mode)
    {
        _sp = sp;
        _mode = mode;
    }

    public void StartKiosk()
    {
        // Hər başlatmada yeni instans — köhnə state (aktiv işçi, kart data) sızmasın
        var vm = _sp.GetRequiredService<KioskShellViewModel>();

        // Kiosk AÇIQ sessiyanın içindən açılırsa, kimlik ARTIQ məlumdur. Ötürülməsəydi
        // kiosk kimliyi yalnız PIN-ə görə tapar və başqasının PIN-i sessiyanı onun adına
        // açardı (bax `KioskShellViewModel.ExpectedEmployeeId`). Xüsusi terminal rejimində
        // (`--kiosk`, heç kim login etməyib) dəyər `null` qalır və davranış dəyişmir.
        var actor = _sp.GetService(typeof(ICurrentActorContext)) as ICurrentActorContext;
        if (actor is { IsAuthenticated: true } && actor.ActorId != Guid.Empty)
            vm.ExpectedEmployeeId = actor.ActorId;
        var kiosk = new KioskWindow(
            vm,
            KioskChrome.For(_mode),
            _sp.GetService(typeof(ILogger<KioskWindow>)) as ILogger<KioskWindow>);
        vm.StartOnPinPad();
        kiosk.Show();
    }
}
