using System;
using System.Collections;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Input;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Haulix collapsible sidebar. En 240 (expanded) ↔ 64 (collapsed), 200ms
/// CubicEaseInOut. Items <see cref="IEnumerable"/> — ShellViewModel.NavItem record
/// şəklinin (Route/TitleAz/IconKind) drop-in variantı, yenidən elan olunmur.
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

    public AppSidebar()
    {
        InitializeComponent();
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
        if (d is AppSidebar s)
        {
            s.NavList.ItemsSource = e.NewValue as IEnumerable;
            s.ApplyActiveState();
        }
    }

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
        ToggleIcon.Kind = expanded
            ? MaterialDesignThemes.Wpf.PackIconKind.ChevronLeft
            : MaterialDesignThemes.Wpf.PackIconKind.ChevronRight;
        UpdateLabelVisibility(expanded);
    }

    private void UpdateLabelVisibility(bool expanded)
    {
        // Bütün item-lərin daxili "NavLabel" TextBlock-larını gizlət/göstər. Container qenerasiyası
        // hələ tam bitməmiş ola bilər — ItemContainerGenerator.Status yoxlanılır.
        for (var i = 0; i < NavList.Items.Count; i++)
        {
            if (NavList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
            cp.ApplyTemplate();
            if (FindDescendant<TextBlock>(cp, "NavLabel") is TextBlock t)
                t.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ApplyActiveState()
    {
        for (var i = 0; i < NavList.Items.Count; i++)
        {
            if (NavList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
            cp.ApplyTemplate();
            var routeVal = ExtractRoute(NavList.Items[i]);
            var isActive = !string.IsNullOrEmpty(routeVal) && string.Equals(routeVal, CurrentRoute, StringComparison.Ordinal);
            if (FindDescendant<Border>(cp, "ActiveBar") is Border bar)
                bar.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
            if (FindDescendant<Button>(cp, null) is Button btn)
                btn.Background = isActive ? (TryFindResource("Nav.HoverBg") as System.Windows.Media.Brush) : System.Windows.Media.Brushes.Transparent;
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
