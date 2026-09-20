using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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

        // Pərdə görünən kimi tam pəncərəyə yayılır (bax `StretchToWindow`).
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) StretchToWindow();
            else Margin = new Thickness(0);
        };

        // Ölçü dəyişəndə (pəncərə böyüdüləndə, yan menyu yığılanda) yenidən hesablanır —
        // əks halda pərdə köhnə ölçüdə qalıb bir tərəfi açıq qoyardı.
        SizeChanged += (_, _) => { if (IsVisible) StretchToWindow(); };
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    /// <summary>
    /// PƏRDƏNİ TAM PƏNCƏRƏYƏ YAYIR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> overlay hər ekranın öz kök <c>Grid</c>-inin uşağıdır, o Grid isə
    /// <c>Margin="{StaticResource Padding.Md}"</c> (16px) daşıyır; üstəlik <c>MainWindow</c>-un
    /// məzmun <c>ContentControl</c>-u <c>Padding.Lg</c> (24px) qoyur. Nəticədə qara pərdə
    /// hər tərəfdən ~40px içəridə dayanırdı və ətrafında haşiyə qalırdı. Sürüşdürmə
    /// zolağı, status sətri və ekranın öz kartları həmin haşiyəni qeyri-bərabər göstərirdi —
    /// istifadəçi bunu «simmetrik deyil» kimi görür.
    /// </para>
    /// <para>
    /// <b>Niyə mənfi kənar, ekranları yenidən qurmaq DEYİL:</b> overlay 32 ekranda işlədilir.
    /// Hər birinin kök Grid-ini bölmək (kənarsız xarici + kənarlı daxili) 32 ayrı redaktə
    /// deməkdir və biri unudulsa qüsur məhz orada qalar — üstəlik <c>ContentControl</c>-un
    /// öz padding-i onsuz da yerində qalardı, yəni «tam ekran» yenə alınmazdı. Burada isə
    /// düzəliş TƏK yerdədir və nə qədər dərində yerləşməsindən asılı olmayaraq işləyir.
    /// </para>
    /// <para>
    /// <b>Niyə təhlükəsizdir:</b> mənfi kənar yalnız pərdə GÖRÜNƏNDƏ tətbiq olunur və
    /// gizlənəndə sıfırlanır. WPF-də <c>Grid</c> uşaqlarını default olaraq kəsmir
    /// (<c>ClipToBounds=false</c>), ona görə element valideynin sərhədindən kənara çıxa bilir;
    /// pəncərənin öz sərhədi isə onsuz da kəsir. Hit-test artıq <c>IsVisible</c>-a bağlıdır,
    /// yəni gizli halda heç nəyi tutmur.
    /// </para>
    /// <para>
    /// Hesablama <c>TransformToAncestor</c> ilə aparılır: overlay-in pəncərə kökünə görə
    /// FAKTİKİ yeri ölçülür, yəni aradakı bütün padding/margin qatları — indi və gələcəkdə —
    /// avtomatik nəzərə alınır. Sabit 40px yazmaq həmin qatlar dəyişən kimi sınardı.
    /// </para>
    /// </summary>
    private void StretchToWindow()
    {
        // Sıfırla: köhnə mənfi kənar yeni ölçmənin nəticəsini pozardı.
        if (Margin.Left != 0 || Margin.Top != 0 || Margin.Right != 0 || Margin.Bottom != 0)
        {
            Margin = new Thickness(0);
            UpdateLayout();
        }

        var window = Window.GetWindow(this);
        if (window?.Content is not UIElement root || !IsLoaded) return;

        try
        {
            var offset = TransformToAncestor(root).Transform(new Point(0, 0));
            var stretch = ComputeStretchMargin(
                offset, root.RenderSize, new Size(ActualWidth, ActualHeight));

            if (stretch is Thickness m) Margin = m;
        }
        catch (InvalidOperationException)
        {
            // `TransformToAncestor` element vizual ağacda deyilsə atır (keçid anında ola
            // bilər). Pərdə həmin halda sadəcə öz sahəsində qalır — sükutla pisləşmə yox,
            // əvvəlki davranışa qayıdış.
        }
    }

    /// <summary>
    /// Pərdəni kök elementin tam sahəsinə yayan mənfi kənarı hesablayır;
    /// tətbiq edilməməlidirsə <c>null</c>.
    ///
    /// <para>
    /// <b>Ayrıca, saf metoddur ki, SINANA bilsin.</b> WPF layout-unu test mühitində
    /// qaldırmaq bütün tema lüğətlərini (MaterialDesign + 13 Kompas faylı) yükləməyi
    /// tələb edir və <c>Application</c> obyekti proses üzrə TƏKDİR — həmin qurğu digər
    /// UI testləri ilə toqquşardı. Səhv edilə bilən hissə isə məhz bu hesablamadır:
    /// wiring (görünəndə çağır, gizlənəndə sıfırla) bir neçə sətirdir və gözlə oxunur.
    /// </para>
    /// </summary>
    /// <param name="offset">Pərdənin kök elementə görə sol-üst nöqtəsi.</param>
    /// <param name="rootSize">Kök elementin ölçüsü (pəncərənin məzmun sahəsi).</param>
    /// <param name="ownSize">Pərdənin cari ölçüsü.</param>
    internal static Thickness? ComputeStretchMargin(Point offset, Size rootSize, Size ownSize)
    {
        var left = offset.X;
        var top = offset.Y;
        var right = rootSize.Width - left - ownSize.Width;
        var bottom = rootSize.Height - top - ownSize.Height;

        // Mənfi dəyər gözlənilməzdir (pərdə kökdən BÖYÜKdür və ya kökdən kənardadır) —
        // belə halda TOXUNMURUQ: müsbətə yuvarlaqlaşdırmaq pərdəni sürüşdürər və
        // vəziyyəti PİSLƏŞDİRƏRDİ.
        if (left < 0 || top < 0 || right < 0 || bottom < 0) return null;

        // Ölçülməmiş element (0×0) və ya sıfır ölçülü kök — hesablama mənasızdır.
        if (rootSize.Width <= 0 || rootSize.Height <= 0) return null;

        // Artıq tam örtürsə mənfi kənara ehtiyac yoxdur; sıfır Thickness qaytarmaq
        // lazımsız layout dövrü yaradardı.
        if (left == 0 && top == 0 && right == 0 && bottom == 0) return null;

        return new Thickness(-left, -top, -right, -bottom);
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
