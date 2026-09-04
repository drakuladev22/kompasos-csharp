using System;
using System.Collections;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Input;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Haulix yan menyu. Defolt görünüş dar İKON RELSİdir (64 px, adsız, ToolTip-li);
/// genişlənmiş 240 px rejim mətn etiketlərini açır. 200ms CubicEaseInOut.
/// Items <see cref="IEnumerable"/> — ShellViewModel.NavItem record şəklinin
/// (Route/TitleAz/IconKind) drop-in variantı, yenidən elan olunmur.
/// </summary>
public partial class AppSidebar : UserControl
{
    public const double ExpandedWidth = 240;
    public const double CollapsedWidth = 64;
    public const int AnimationMs = 200;

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(AppSidebar),
        new PropertyMetadata(true, OnIsExpandedChanged));

    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(IEnumerable), typeof(AppSidebar),
        new PropertyMetadata(null, OnItemsChanged));

    public static readonly DependencyProperty CurrentRouteProperty = DependencyProperty.Register(
        nameof(CurrentRoute), typeof(string), typeof(AppSidebar),
        new PropertyMetadata(null, OnCurrentRouteChanged));

    public static readonly DependencyProperty NavigateCommandProperty = DependencyProperty.Register(
        nameof(NavigateCommand), typeof(ICommand), typeof(AppSidebar),
        new PropertyMetadata(null));

    public static readonly DependencyProperty SignOutCommandProperty = DependencyProperty.Register(
        nameof(SignOutCommand), typeof(ICommand), typeof(AppSidebar),
        new PropertyMetadata(null));

    public AppSidebar()
    {
        InitializeComponent();

        // ─────────────────────────────────────────────────────────────────────
        // NİYƏ GENERATOR HADİSƏSİ, `OnItemsChanged` KİFAYƏT ETMİR:
        //
        // Menyu `ObservableCollection`-dur və `ShellViewModel.RefreshNavItems` onu
        // login/logout-da TƏMİZLƏYİB YENİDƏN DOLDURUR. `ItemsSource` istinadı isə
        // dəyişmir → `Items` DP callback-i BİR DƏFƏ, hələ kolleksiya boş ikən işləyir.
        // Nəticə (screenshot ilə tutuldu): sidebar 240 px açıq olsa da nav ADLARI
        // gizli qalır və aktiv element işarələnmir, çünki hər iki vizual konteynerlərə
        // baxır, konteynerlər isə sonradan yaranır.
        //
        // `StatusChanged` konteynerlər HƏR dəfə yenidən qurulanda atəşlənir — həm ilk
        // bind-də, həm hər kolleksiya dəyişikliyində. Hadisə UI thread-də (dispatcher)
        // gəlir, ona görə əlavə marshalling lazım deyil.
        // ─────────────────────────────────────────────────────────────────────
        NavList.ItemContainerGenerator.StatusChanged += OnContainersStatusChanged;
    }

    private void OnContainersStatusChanged(object? sender, EventArgs e)
    {
        if (NavList.ItemContainerGenerator.Status
            == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
        {
            RefreshItemVisuals();
        }
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public IEnumerable? Items
    {
        get => (IEnumerable?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public string? CurrentRoute
    {
        get => (string?)GetValue(CurrentRouteProperty);
        set => SetValue(CurrentRouteProperty, value);
    }

    /// <summary>Route stringi verib naviqasiya edən komanda (parameter = route).</summary>
    public ICommand? NavigateCommand
    {
        get => (ICommand?)GetValue(NavigateCommandProperty);
        set => SetValue(NavigateCommandProperty, value);
    }

    /// <summary>
    /// Relsin altındakı çıxış düyməsinin komandası. Sistemdən çıxış HƏR rol üçün
    /// icazəlidir, ona görə bu düymə «görmək = səlahiyyət» qaydasına toxunmur.
    /// </summary>
    public ICommand? SignOutCommand
    {
        get => (ICommand?)GetValue(SignOutCommandProperty);
        set => SetValue(SignOutCommandProperty, value);
    }

    /// <summary>
    /// Effektiv məqsəd eni — animasiya bitdikdə <see cref="System.Windows.FrameworkElement.Width"/>
    /// bu qiymətdə oturacaq. Test-in animasiyanı gözləmədən yoxlamaq üçün.
    /// </summary>
    public double EffectiveWidth => IsExpanded ? ExpandedWidth : CollapsedWidth;

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppSidebar s) s.AnimateWidth((bool)e.NewValue);
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not AppSidebar s) return;
        s.NavList.ItemsSource = e.NewValue as IEnumerable;
        s.RefreshItemVisuals();

        // Konteyner generasiyası SİNXRON deyil: `ItemsSource` təyin ediləndə item-lərin
        // ContentPresenter-ləri hələ mövcud olmaya bilər, yəni yuxarıdakı çağırış heç nə
        // tapmır. Nəticə: login-dən sonra menyu genişlənmiş rejimdə açılsa etiketlər
        // GİZLİ qalırdı və aktiv element işarələnmirdi. Render-dən sonra bir daha
        // tətbiq edirik. Dispatcher UI thread-ə bağlıdır — bu metod onsuz da yalnız
        // orada işləyir (DP callback), ona görə əlavə marshalling lazım deyil.
        s.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(s.RefreshItemVisuals));
    }

    /// <summary>
    /// Konteynerlərə baxan yeganə vizual — aktiv elementin nişanı/rəngi.
    /// (Etiket görünüşü XAML-da birbaşa bind olunub, buradan idarə edilmir.)
    /// </summary>
    private void RefreshItemVisuals() => ApplyActiveState();

    private static void OnCurrentRouteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppSidebar s) s.ApplyActiveState();
    }

    private void AnimateWidth(bool expanded)
    {
        var target = expanded ? ExpandedWidth : CollapsedWidth;
        var anim = new DoubleAnimation
        {
            To = target,
            Duration = TimeSpan.FromMilliseconds(AnimationMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        Root.BeginAnimation(WidthProperty, anim);
        // Hamburger → «MenuOpen» (oxlu variant) genişlənmiş halda: düymənin nə edəcəyi
        // ikonun özündən oxunur. Chevron tək başına «menyu» oxunmurdu.
        ToggleIcon.Kind = expanded
            ? MaterialDesignThemes.Wpf.PackIconKind.MenuOpen
            : MaterialDesignThemes.Wpf.PackIconKind.Menu;
        // Etiketlər açılıb-bağlananda aktiv elementin mətn rəngi də yenilənməlidir.
        ApplyActiveState();
    }

    // ETİKET GÖRÜNÜŞÜ ARTIQ KODDA İDARƏ OLUNMUR.
    // Əvvəl konteynerləri gəzən `UpdateLabelVisibility` metodu vardı və İŞLƏMİRDİ:
    // `ItemsControl` konteynerləri asinxron qurur, menyu isə login-də təmizlənib
    // yenidən dolur — metod çağırılanda ya konteyner yox idi, ya da yeni yaranan
    // konteynerlər XAML defoltu (Collapsed) ilə qalırdı. Nəticədə sidebar 240 px
    // açılırdı, amma ad ETİKETLƏRİ görünmürdü (screenshot ilə tutuldu).
    // İndi hər etiketin `Visibility`-si birbaşa `AppSidebar.IsExpanded`-a bağlıdır
    // (bax AppSidebar.xaml) — WPF-in özü hər yeni konteynerə tətbiq edir, generator
    // vaxtından tam asılısızdır.

    /// <summary>
    /// Aktiv elementi YUMŞAQ KÜNCLÜ KVADRATla işarələyir: fon <c>Nav.ActiveBg</c>,
    /// ikon və mətn isə əks rəngə (<c>Nav.ActiveText</c>) keçir. Adsız relsdə seçilmiş
    /// elementin aydın görünməsi bu üç dəyişikliyin hamısından asılıdır.
    ///
    /// <para>
    /// <b>DAİRƏ/HƏB DEYİL — bu, istifadəçi tələbidir:</b> «proqramda oval heç nə görməyim».
    /// Formanı bu metod yox, <c>AppSidebar.xaml</c>-dakı <c>ActivePill</c> borderin
    /// <c>CornerRadius="10"</c> dəyəri təyin edir (ad tarixi səbəbdən «Pill» qalıb).
    /// Burada yalnız FON FIRÇASI qoyulur — radius dəyişdirilməməlidir.
    /// </para>
    /// </summary>
    private void ApplyActiveState()
    {
        var activeBg = TryFindResource("Nav.ActiveBg") as System.Windows.Media.Brush;
        var activeFg = TryFindResource("Nav.ActiveText") as System.Windows.Media.Brush;
        var idleIcon = TryFindResource("Nav.ItemIcon") as System.Windows.Media.Brush;
        var idleText = TryFindResource("Nav.ItemText") as System.Windows.Media.Brush;

        for (var i = 0; i < NavList.Items.Count; i++)
        {
            if (NavList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
            cp.ApplyTemplate();
            var routeVal = ExtractRoute(NavList.Items[i]);
            var isActive = !string.IsNullOrEmpty(routeVal) && string.Equals(routeVal, CurrentRoute, StringComparison.Ordinal);

            if (FindDescendant<Border>(cp, "ActivePill") is Border pill)
                pill.Background = isActive ? activeBg : System.Windows.Media.Brushes.Transparent;
            if (FindDescendant<MaterialDesignThemes.Wpf.PackIcon>(cp, "NavIcon") is { } icon)
                icon.Foreground = isActive ? activeFg : idleIcon;
            if (FindDescendant<TextBlock>(cp, "NavLabel") is TextBlock label)
                label.Foreground = isActive ? activeFg : idleText;
        }
    }

    private static string? ExtractRoute(object item)
    {
        // NavItem record `Route` property (ShellViewModel-də bəyan olunub) — reflection ilə oxu
        // ki, bura ViewModels-dən asılılıq yaratmayaq.
        return item?.GetType().GetProperty("Route")?.GetValue(item) as string;
    }

    private void ToggleButton_Click(object sender, RoutedEventArgs e)
    {
        IsExpanded = !IsExpanded;
    }

    private void NavItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string route) return;
        if (NavigateCommand?.CanExecute(route) == true)
            NavigateCommand.Execute(route);
        CurrentRoute = route;
    }

    private void SignOutButton_Click(object sender, RoutedEventArgs e)
    {
        if (SignOutCommand?.CanExecute(null) == true)
            SignOutCommand.Execute(null);
    }

    private static T? FindDescendant<T>(DependencyObject root, string? name) where T : FrameworkElement
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t && (name is null || t.Name == name)) return t;
            if (FindDescendant<T>(child, name) is T nested) return nested;
        }
        return null;
    }
}
