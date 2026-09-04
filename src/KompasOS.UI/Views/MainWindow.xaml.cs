using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _clock;

    public MainWindow()
    {
        InitializeComponent();
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => AppStatusBar.ServerTime = $"local · {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
        _clock.Start();

        // Ctrl+Shift+K → Recovery ekranı (SPEC CSHARP-6 FAZA 2 tələbi)
        var recoveryGesture = new KeyGesture(Key.K, ModifierKeys.Control | ModifierKeys.Shift);
        InputBindings.Add(new KeyBinding(new RelayCommandProxy(OpenRecovery), recoveryGesture));
    }

    private void OpenRecovery()
    {
        if (DataContext is ShellViewModel vm && vm.NavigateCommand.CanExecute("recovery"))
            vm.NavigateCommand.Execute("recovery");
    }

    // QEYD — `SizeChanged` ilə avtomatik genişlənmə SİLİNDİ (redizayn).
    // Yeni dizaynda yan menyu daimi 64 px İKON RELSİDİR; en ≥900 px olanda onu
    // avtomatik 240 px-ə açmaq relsi hər tam ekranda geri sındırırdı. Genişlənmiş
    // rejim indi yalnız istifadəçinin öz kliki ilə (relsin altındakı chevron) açılır.

    /// <summary>Minimal ICommand adapter — MVVM Toolkit-in RelayCommand-ı kimi.</summary>
    private sealed class RelayCommandProxy : ICommand
    {
        private readonly Action _action;
        public RelayCommandProxy(Action action) => _action = action;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _action();
    }
}
