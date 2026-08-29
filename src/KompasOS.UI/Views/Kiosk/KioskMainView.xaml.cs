using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Threading;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Kiosk;

public partial class KioskMainView : UserControl
{
    private readonly DispatcherTimer _clock;
    private static readonly CultureInfo Locale = new("az-Latn-AZ");

    public KioskMainView(KioskViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Canlı saat — dispatcher timer UI thread-ində tick verir; başqa thread-dən
        // UI-a yazmaqdan qorunma avtomatikdir. Interval 1s: saniyə göstərilir və
        // daha seyrək tıqlama saatı "donmuş" göstərərdi.
        _clock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateClock();

        Loaded += (_, _) => { UpdateClock(); _clock.Start(); };
        Unloaded += (_, _) => _clock.Stop();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        KioskClockText.Text = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        KioskDateText.Text = now.ToString("dd MMMM yyyy · dddd", Locale);
    }
}
