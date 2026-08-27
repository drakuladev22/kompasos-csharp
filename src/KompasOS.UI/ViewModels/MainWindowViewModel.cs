using System;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Baseline MainWindow ViewModel. FAZA 4-də DI-container + NavigationService əlavə olunacaq.
/// Hələlik yalnız Kompas dizayn sisteminin canlı XAML-a çatdığını göstərir.
/// </summary>
public partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _serverTimeDisplay = string.Empty;

    private readonly DispatcherTimer _clock;

    public MainWindowViewModel()
    {
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => Refresh();
        _clock.Start();
        Refresh();
    }

    private void Refresh()
    {
        // SPEC Faza 12: biznes qərarları lokal saatla verilmir.
        // Bu göstərici sırf UI heartbeat-idir — server-vaxtı FAZA 5-də bağlanacaq.
        ServerTimeDisplay = $"local · {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
    }
}
