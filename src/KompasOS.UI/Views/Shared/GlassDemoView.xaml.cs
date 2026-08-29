using System;
using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.Controls.LiquidGlass;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Faza 8 smoke: bir GlassPanel + Modal + Toast + Float göstərir. Sidebar-da qeydiyyatı
/// YOXDUR — yalnız `glass-demo` route ilə əlçatan development smoke ekranı.
/// </summary>
public partial class GlassDemoView : UserControl
{
    public GlassDemoView()
    {
        InitializeComponent();
    }

    private void OpenModal_Click(object sender, RoutedEventArgs e) =>
        DemoModal.Visibility = Visibility.Visible;

    private void CloseModal_Click(object sender, RoutedEventArgs e) => DemoModal.Close();

    private void ShowToast_Click(object sender, RoutedEventArgs e)
    {
        var toast = new GlassToast
        {
            Message = "Toast göründü — 3 saniyəyə fade-out olacaq.",
            ToastType = ToastType.Success,
            Duration = TimeSpan.FromSeconds(3),
        };
        toast.Dismissed += (_, _) => ToastHost.Children.Remove(toast);
        ToastHost.Children.Add(toast);
        toast.Show();
    }

    private void ToggleFloat_Click(object sender, RoutedEventArgs e) =>
        ChatFloat.IsExpanded = !ChatFloat.IsExpanded;
}
