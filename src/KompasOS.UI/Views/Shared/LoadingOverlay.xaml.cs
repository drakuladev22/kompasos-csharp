using System.Windows;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Semi-transparent loading overlay. Standart istifadə:
///   <shared:LoadingOverlay Message="{Binding LoadingMessage}"
///                           Visibility="{Binding IsBusy, Converter={StaticResource BoolToVisibility}}" />
/// </summary>
public partial class LoadingOverlay : UserControl
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(LoadingOverlay),
        new PropertyMetadata("Yüklənir…", OnMessageChanged));

    public LoadingOverlay()
    {
        InitializeComponent();
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    private static void OnMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LoadingOverlay overlay)
        {
            overlay.MessageText.Text = string.IsNullOrWhiteSpace(e.NewValue as string)
                ? "Yüklənir…"
                : (string)e.NewValue;
        }
    }
}
