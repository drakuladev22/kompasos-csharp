using System.Windows;
using System.Windows.Controls;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Haulix alt status bar: 32px. Sol server saatı (mono), orta tenant adı, sağ DB status
/// (Aktiv=yaşıl / Diqqət=amber reconnect / Problem=qırmızı offline). Saat müntəzəm
/// tick-ini pəncərənin öz timer-i verməlidir — bura yalnız DP oxunur.
/// </summary>
public partial class AppStatusBar : UserControl
{
    public static readonly DependencyProperty ServerTimeProperty = DependencyProperty.Register(
        nameof(ServerTime), typeof(string), typeof(AppStatusBar),
        new PropertyMetadata(string.Empty, OnServerTimeChanged));

    public static readonly DependencyProperty TenantNameProperty = DependencyProperty.Register(
        nameof(TenantName), typeof(string), typeof(AppStatusBar),
        new PropertyMetadata(string.Empty, OnTenantNameChanged));

    public static readonly DependencyProperty DbStatusProperty = DependencyProperty.Register(
        nameof(DbStatus), typeof(StatusKind), typeof(AppStatusBar),
        new PropertyMetadata(StatusKind.Aktiv, OnDbStatusChanged));

    public AppStatusBar()
    {
        InitializeComponent();
    }

    public string ServerTime
    {
        get => (string)GetValue(ServerTimeProperty);
        set => SetValue(ServerTimeProperty, value);
    }

    public string TenantName
    {
        get => (string)GetValue(TenantNameProperty);
        set => SetValue(TenantNameProperty, value);
    }

    public StatusKind DbStatus
    {
        get => (StatusKind)GetValue(DbStatusProperty);
        set => SetValue(DbStatusProperty, value);
    }

    private static void OnServerTimeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppStatusBar b) b.ServerTimeText.Text = (string)e.NewValue ?? string.Empty;
    }

    private static void OnTenantNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppStatusBar b) b.TenantNameText.Text = (string)e.NewValue ?? string.Empty;
    }

    private static void OnDbStatusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppStatusBar b)
        {
            b.DbBadge.Kind = (StatusKind)e.NewValue;
            b.DbBadge.Label = (StatusKind)e.NewValue switch
            {
                StatusKind.Aktiv => "DB Bağlı",
                StatusKind.Diqqət => "DB Yenidən qoşulur",
                StatusKind.Problem => "DB Oflayn",
                _ => "DB",
            };
        }
    }
}
