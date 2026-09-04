using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KompasOS.UI.Controls.HaulixShell;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Yan menyudakı AKTİV element nişanının FORMASI — «kvadratdır, oval deyil» qaydası
/// FAKTİKİ RENDER ÖLÇÜSÜ ilə kilidlənir.
///
/// <para>
/// <b>Niyə mətn yoxlaması kifayət etmir:</b> <see cref="NoOvalShapesTests"/> XAML-da
/// <c>&lt;Ellipse&gt;</c> və həb radiusu axtarır — və bu nişan hər iki yoxlamadan KEÇİRDİ:
/// forma <c>Border</c> idi, radiusu isə cəmi 10. Oval yenə də görünürdü, çünki problem
/// radiusda YOX, HÜNDÜRLÜKDƏ idi: şablondakı <c>ContentPresenter</c> şaquli olaraq
/// uzanmadığı üçün nişan düymənin 40 px-ni yox, ikonun ~24 px-ni alırdı. 24 hündürlükdə
/// radius 10 praktiki olaraq tam yuvarlaq uc deməkdir → həb.
/// </para>
///
/// <para>
/// Ona görə bu test formanı DEKLARASİYADAN deyil, ÖLÇÜLƏN nəticədən yoxlayır: layout
/// keçirilir və nişanın eni ilə hündürlüyü müqayisə olunur. Radius, padding, şablon və ya
/// hündürlük — hansı biri dəyişsə də, forma ovala qayıdan kimi test sınır.
/// </para>
/// </summary>
public class NavActiveIndicatorShapeTests
{
    /// <summary>Yığılmış relsdə nişan KVADRAT olmalıdır (en == hündürlük).</summary>
    [Fact]
    public void Collapsed_Rail_Active_Indicator_Is_Square_Not_A_Pill() => Sta.Run(() =>
    {
        var pill = MeasureActivePill(expanded: false);

        // ÖLÇÜLMÜŞ dəyər (`Actual*`) oxunur — `Width`/`Height` deklarasiya dəyəridir və
        // burada təyin olunmadığı üçün NaN-dır, yəni forma haqqında heç nə demir.
        Assert.True(pill.ActualHeight > 0, "Nişan ölçülmədi — layout keçmədi.");

        // Kvadrat: en ilə hündürlük arasında 2 px-dən artıq fərq olmamalıdır
        // (SnapsToDevicePixels yuvarlaqlaşdırması üçün pay).
        Assert.True(
            System.Math.Abs(pill.ActualWidth - pill.ActualHeight) <= 2.0,
            $"Aktiv nişan KVADRAT deyil: {pill.ActualWidth}×{pill.ActualHeight}. " +
            "Yığılmış relsdə hər iki ölçü düymənin hündürlüyünə (40) bərabər olmalıdır. " +
            "Ən çox rast gəlinən səbəb: şablonda `ContentPresenter` `VerticalAlignment=\"Stretch\"` deyil.");
    });

    /// <summary>
    /// Radius hündürlüyün YARISINA çatmamalıdır — çatarsa uclar tam yuvarlaqlaşır və
    /// forma nə qədər «Border» adlansa da OVAL görünür. Bu, formanın riyazi tərifidir.
    /// </summary>
    [Fact]
    public void Active_Indicator_Corner_Radius_Never_Reaches_Half_Its_Height() => Sta.Run(() =>
    {
        foreach (var expanded in new[] { false, true })
        {
            var pill = MeasureActivePill(expanded);
            var radius = pill.CornerRadius.TopLeft;
            var half = pill.ActualHeight / 2.0;

            Assert.True(
                radius < half - 2.0,
                $"Künc radiusu ({radius}) nişanın hündürlüyünün yarısına ({half}) çox yaxındır " +
                $"(genişlənmiş={expanded}) — uclar yuvarlaqlaşır, forma HƏB olur.");
        }
    });

    /// <summary>
    /// Nişanı qurur, layout keçirir və <c>ActivePill</c> Border-in ölçülmüş halını qaytarır.
    /// Ölçmə üçün <see cref="UIElement.Measure"/> + <see cref="UIElement.Arrange"/> lazımdır —
    /// pəncərə göstərilmədən ActualWidth/ActualHeight sıfır qalır.
    /// </summary>
    private static Border MeasureActivePill(bool expanded)
    {
        var sidebar = new AppSidebar { IsExpanded = expanded };

        // TEMA LÜĞƏTİ MƏCBURİ YÜKLƏNİR. Nav düyməsi stilini `{DynamicResource
        // HaulixSidebar.NavItemButton}` ilə alır; `Application` olmadan o açar HEÇ YERDƏ
        // tapılmır və WPF sükutla WPF-in DEFOLT düymə şablonuna düşür. Onda ölçü
        // istehsalatdakı formanı YOX, defolt şablonun padding-ini əks etdirir — yəni test
        // yaşıl/qırmızı olsa da HEÇ NƏ sübut etmir. (İlk qaçışda məhz belə oldu: 22 px.)
        sidebar.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new System.Uri(
                "pack://application:,,,/KompasOS.UI;component/Themes/HaulixShell.xaml",
                System.UriKind.Absolute),
        });

        // Bir nav elementi kifayətdir; aktivlik `CurrentRoute` uyğunluğu ilə qurulur.
        sidebar.Items = new[] { new NavProbe("fines-review", "Cərimə İcmalı", "CashMultiple") };
        sidebar.CurrentRoute = "fines-review";

        // ANİMASİYANIN SON VƏZİYYƏTİ ƏL İLƏ QURULUR. `IsExpanded` eni `DoubleAnimation`
        // ilə dəyişir; test mühitində animasiya saatı işləmədiyi üçün en 240-da ilişib
        // qalır və yığılmış rels ölçülməz olur (ilk qaçışda 215 px çıxdı). Animasiyanı
        // dayandırıb bitmiş dəyəri qoyuruq — ölçülən şey istehsalatdakı SON vəziyyətdir.
        // `FindName` işlədilir, vizual ağac gəzişi YOX: `Root` kontrolun ÖZ XAML
        // namescope-undadır və layout-dan ƏVVƏL vizual ağacda hələ mövcud deyil.
        var root = sidebar.FindName("Root") as Border;
        Assert.NotNull(root);
        root!.BeginAnimation(FrameworkElement.WidthProperty, null);
        root.Width = sidebar.EffectiveWidth;

        sidebar.Measure(new Size(double.PositiveInfinity, 600));
        sidebar.Arrange(new Rect(0, 0, sidebar.EffectiveWidth, 600));
        sidebar.UpdateLayout();

        var pill = FindByName<Border>(sidebar, "ActivePill");
        Assert.NotNull(pill);
        return pill!;
    }

    /// <summary>Nav elementinin formasını təqlid edən minimal tip — `Route`/`TitleAz`/`IconKind`
    /// adları ilə bağlanır (AppSidebar onları reflection/binding ilə oxuyur).</summary>
    private sealed record NavProbe(string Route, string TitleAz, string IconKind);

    private static T? FindByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T fe && fe.Name == name) return fe;

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindByName<T>(VisualTreeHelper.GetChild(root, i), name);
            if (found is not null) return found;
        }
        return null;
    }
}
