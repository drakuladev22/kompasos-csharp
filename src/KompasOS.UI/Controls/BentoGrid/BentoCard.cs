using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Controls.BentoGrid;

/// <summary>
/// Fluent 2 üslublu bento kartı — <see cref="IBentoCard"/> vasitəsilə
/// <see cref="BentoGrid"/>-ə öz <see cref="Size"/>-ını bildirir.
/// Chrome (radius/shadow/border) DynamicResource ilə tema-adaptivdir.
/// </summary>
public class BentoCard : ContentControl, IBentoCard
{
    static BentoCard()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(BentoCard), new FrameworkPropertyMetadata(typeof(BentoCard)));
    }

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(BentoCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(CardSize), typeof(BentoCard),
            new FrameworkPropertyMetadata(CardSize.Small, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(nameof(AccentColor), typeof(Brush), typeof(BentoCard), new PropertyMetadata(null));

    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(PackIconKind?), typeof(BentoCard), new PropertyMetadata(null));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public CardSize Size
    {
        get => (CardSize)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public Brush? AccentColor
    {
        get => (Brush?)GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    public PackIconKind? Icon
    {
        get => (PackIconKind?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }
}
