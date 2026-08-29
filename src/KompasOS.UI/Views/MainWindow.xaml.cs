using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _clock;
    private const double SidebarAutoCollapseWidth = 900; // bu boydan az → sidebar avtomatik daralır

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

    /// <summary>
    /// Responsive layout: pəncərə dar olanda sidebar avtomatik collapsed
    /// (yalnız ikon), geniş olanda expanded. Manual toggle-i override etmir —
    /// istifadəçi son dəfə seçdiyi vəziyyəti saxlayır dedikdə override etməmək lazımdır,
    /// amma boyun dəyişməsi tərəfi tab-a görə tərs tıqlanır — MinWidth-i yeni "540" tutur.
    /// </summary>
    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is ShellViewModel vm)
        {
            var shouldExpand = e.NewSize.Width >= SidebarAutoCollapseWidth;
            if (vm.IsSidebarExpanded != shouldExpand)
                vm.IsSidebarExpanded = shouldExpand;
        }
    }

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
