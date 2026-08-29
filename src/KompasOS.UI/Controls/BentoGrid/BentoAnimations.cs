using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KompasOS.UI.Controls.BentoGrid;

/// <summary>
/// Bento kartlarının staggered "load-in" animasiyası — fade + micro-scale, 50ms addım.
/// Erişilebilirlik: OS animasiyaları söndürülübsə (ClientAreaAnimation=false və ya
/// reduced-motion), animasiya keçilir və uşaqlar birbaşa görünür qalır.
/// </summary>
public static class BentoAnimations
{
    public static readonly DependencyProperty AttachProperty =
        DependencyProperty.RegisterAttached(
            "Attach",
            typeof(bool),
            typeof(BentoAnimations),
            new PropertyMetadata(false, OnAttachChanged));

    public static void SetAttach(DependencyObject element, bool value) => element.SetValue(AttachProperty, value);
    public static bool GetAttach(DependencyObject element) => (bool)element.GetValue(AttachProperty);

    private static void OnAttachChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel panel) return;
        if ((bool)e.NewValue) AttachToPanel(panel);
    }

    /// <summary>XAML `BentoAnimations.Attach="True"`-nin proqramatik ekvivalentidir.</summary>
    public static void AttachToGrid(BentoGrid grid) => AttachToPanel(grid);

    public static void ApplyStaggeredLoad(Panel container, TimeSpan interval = default)
    {
        if (container == null) return;
        if (container.IsLoaded)
        {
            Play(container, interval);
            return;
        }
        RoutedEventHandler? handler = null;
        handler = (_, _) =>
        {
            container.Loaded -= handler;
            Play(container, interval);
        };
        container.Loaded += handler;
    }

    private static void AttachToPanel(Panel panel)
    {
        if (panel.IsLoaded)
        {
            Play(panel, TimeSpan.FromMilliseconds(50));
        }
        else
        {
            RoutedEventHandler? handler = null;
            handler = (_, _) =>
            {
                panel.Loaded -= handler;
                Play(panel, TimeSpan.FromMilliseconds(50));
            };
            panel.Loaded += handler;
        }
    }

    private static void Play(Panel container, TimeSpan interval)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            EnsureVisible(container);
            return;
        }

        if (interval == default) interval = TimeSpan.FromMilliseconds(50);

        var i = 0;
        foreach (UIElement child in container.Children)
        {
            if (child is not FrameworkElement fe) continue;
            AnimateChild(fe, TimeSpan.FromMilliseconds(interval.TotalMilliseconds * i));
            i++;
        }
    }

    private static void EnsureVisible(Panel container)
    {
        foreach (UIElement child in container.Children)
        {
            if (child is FrameworkElement fe)
            {
                fe.Opacity = 1;
            }
        }
    }

    private static void AnimateChild(FrameworkElement fe, TimeSpan delay)
    {
        // İlkin transform: micro-scale 0.95, RenderTransformOrigin mərkəzdə.
        var scale = new ScaleTransform(0.95, 0.95);
        fe.RenderTransform = scale;
        fe.RenderTransformOrigin = new Point(0.5, 0.5);
        fe.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(220));

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            BeginTime = delay,
            Duration = duration,
            EasingFunction = ease,
        };
        var scaleX = new DoubleAnimation
        {
            From = 0.95,
            To = 1.0,
            BeginTime = delay,
            Duration = duration,
            EasingFunction = ease,
        };
        var scaleY = new DoubleAnimation
        {
            From = 0.95,
            To = 1.0,
            BeginTime = delay,
            Duration = duration,
            EasingFunction = ease,
        };

        fe.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }
}
