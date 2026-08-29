using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Haulix üst pane: 56px hündürlük, logo (32) | axtarış (max 320) | bildiriş bell +
/// CountBadge | avatar. MainWindow-un mövcud titlebar-ı DƏYİŞMİR — Faza 9 apply-agent
/// bunu drop-in edəcək. Axtarışın komandası hələ heç yerə bağlanmır (SearchCommand
/// istifadəçidən gəlir).
/// </summary>
public partial class AppHeader : UserControl
{
    public static readonly DependencyProperty LogoSourceProperty = DependencyProperty.Register(
        nameof(LogoSource), typeof(ImageSource), typeof(AppHeader),
        new PropertyMetadata(null, OnLogoSourceChanged));

    public static readonly DependencyProperty UnreadCountProperty = DependencyProperty.Register(
        nameof(UnreadCount), typeof(int), typeof(AppHeader),
        new PropertyMetadata(0, OnUnreadCountChanged));

    public static readonly DependencyProperty UserInitialsProperty = DependencyProperty.Register(
        nameof(UserInitials), typeof(string), typeof(AppHeader),
        new PropertyMetadata(string.Empty, OnUserInitialsChanged));

    public static readonly DependencyProperty UserNameProperty = DependencyProperty.Register(
        nameof(UserName), typeof(string), typeof(AppHeader),
        new PropertyMetadata(string.Empty, OnUserNameChanged));

    public static readonly DependencyProperty SearchTextProperty = DependencyProperty.Register(
        nameof(SearchText), typeof(string), typeof(AppHeader),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSearchTextChanged));

    public static readonly DependencyProperty SearchCommandProperty = DependencyProperty.Register(
        nameof(SearchCommand), typeof(ICommand), typeof(AppHeader),
        new PropertyMetadata(null));

    public AppHeader()
    {
        InitializeComponent();
    }

    public ImageSource? LogoSource
    {
        get => (ImageSource?)GetValue(LogoSourceProperty);
        set => SetValue(LogoSourceProperty, value);
    }

    public int UnreadCount
    {
        get => (int)GetValue(UnreadCountProperty);
        set => SetValue(UnreadCountProperty, value);
    }

    public string UserInitials
    {
        get => (string)GetValue(UserInitialsProperty);
        set => SetValue(UserInitialsProperty, value);
    }

    public string UserName
    {
        get => (string)GetValue(UserNameProperty);
        set => SetValue(UserNameProperty, value);
    }

    public string SearchText
    {
        get => (string)GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public ICommand? SearchCommand
    {
        get => (ICommand?)GetValue(SearchCommandProperty);
        set => SetValue(SearchCommandProperty, value);
    }

    private static void OnLogoSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h && e.NewValue is ImageSource s) h.LogoImage.Source = s;
    }

    private static void OnUnreadCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.UnreadPill.Count = (int)e.NewValue;
    }

    private static void OnUserInitialsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.Avatar.Initials = (string)e.NewValue ?? string.Empty;
    }

    private static void OnUserNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h)
        {
            // Ad təyin edilibsə və istifadəçi initials göndərməyibsə, Avatar özü ad→initials
            // çıxaracaq deyil — biz yalnız ToolTip yeniləyirik. UserInitials ayrı DP olaraq
            // qalır ki, chained transforms lazım olmasın.
            h.Avatar.ToolTip = e.NewValue as string;
        }
    }

    private static void OnSearchTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h && !string.Equals(h.SearchBox.Text, (string)e.NewValue, System.StringComparison.Ordinal))
            h.SearchBox.Text = (string)e.NewValue ?? string.Empty;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        // TextBox → DP one-way axını (WPF SearchBox.Text-i bind etsək iki tərəfli olur — biz
        // manual sink edirik ki, faza 9-də custom search davranışı asan olsun).
        SearchText = SearchBox.Text;
        if (e.Key == Key.Enter && SearchCommand?.CanExecute(SearchText) == true)
        {
            SearchCommand.Execute(SearchText);
            e.Handled = true;
        }
    }
}
