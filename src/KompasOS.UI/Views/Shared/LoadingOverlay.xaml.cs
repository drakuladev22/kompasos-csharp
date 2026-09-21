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
    ///
    /// <para>
    /// <b>DONMA DÜZƏLİŞİ — burada NƏ VAR İDİ VƏ NİYƏ SİLİNDİ.</b> Metod əvvəlcə
    /// <c>Margin</c>-i sıfırlayıb <b><c>UpdateLayout()</c></b> çağırırdı ki, ölçmə «təmiz»
    /// vəziyyətdə aparılsın. Bu, layout-un özünü qidalandıran dövrəsini yaradırdı:
    /// </para>
    /// <list type="number">
    /// <item><c>SizeChanged</c> → <c>StretchToWindow()</c></item>
    /// <item><c>Margin = 0</c> + <c>UpdateLayout()</c> → sinxron tam layout keçidi</item>
    /// <item>mənfi kənar təyin olunur → layout yenidən etibarsızlaşır</item>
    /// <item>yeni arrange → <c>SizeChanged</c> YENİDƏN atəşlənir → 1-ci bəndə qayıdır</item>
    /// </list>
    /// <para>
    /// Kənar 0 ↔ mənfi arasında ossilyasiya edirdi və hər keçiddə WPF bütün ata zəncirini
    /// <c>InvalidateAutomationAncestors</c> ilə gəzirdi. Dərin vizual ağacda (Grid → Border →
    /// Control → Grid + HaulixShell) bu, UI axınını 6 saniyəyə qədər CPU-da saxlayırdı —
    /// Windows «Not Responding» göstərirdi. Pərdə 32 ekranda işlədildiyi üçün donma HƏR
    /// bölmədə təkrarlanırdı. İki ayrı stack tutulub, ikisi də eyni kadrı göstərdi:
    /// <c>StretchToWindow → UpdateLayout → Arrange → InvalidateAutomationAncestorsCoreHelper</c>.
    /// </para>
    /// <para>
    /// <b>İndi necədir:</b> sıfırlama da, <c>UpdateLayout()</c> da YOXDUR — kənar CARİ
    /// kənara NİSBƏTƏN hesablanır (bax <see cref="ComputeStretchMargin"/>). Pərdə artıq
    /// düz yerdədirsə funksiya <c>null</c> qaytarır və təyinat ÜMUMİYYƏTLƏ baş vermir,
    /// yəni dövrə sabit nöqtədə dayanır: ən çoxu iki layout keçidi.
    /// </para>
    /// </summary>
    private void StretchToWindow()
    {
        var window = Window.GetWindow(this);
        if (window?.Content is not UIElement root || !IsLoaded) return;

        try
        {
            // Ölçmə CARİ kənar tətbiq olunmuş halda aparılır — hesablama da onu nəzərə alır.
            var offset = TransformToAncestor(root).Transform(new Point(0, 0));
            var stretch = ComputeStretchMargin(
                offset, root.RenderSize, new Size(ActualWidth, ActualHeight), Margin);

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
    /// <param name="offset">
    /// Pərdənin kök elementə görə sol-üst nöqtəsi — <b><paramref name="current"/> ARTIQ
    /// tətbiq olunmuş halda</b> ölçülür.
    /// </param>
    /// <param name="rootSize">Kök elementin ölçüsü (pəncərənin məzmun sahəsi).</param>
    /// <param name="ownSize">Pərdənin cari ölçüsü (yenə cari kənarla).</param>
    /// <param name="current">
    /// Pərdəyə HAZIRDA tətbiq olunmuş kənar. Nəticə ona NİSBƏTƏN hesablanır.
    ///
    /// <para>
    /// <b>Niyə nisbi, mütləq deyil:</b> mütləq hesablama ölçmədən əvvəl kənarın
    /// sıfırlanmasını və sinxron <c>UpdateLayout()</c> çağırışını tələb edirdi — məhz o,
    /// 0 ↔ mənfi ossilyasiyası ilə UI axınını dondururdu (bax <see cref="StretchToWindow"/>).
    /// Nisbi hesablama SABİT NÖQTƏYƏ oturur: pərdə düz yerdədirsə bütün boşluqlar 0 olur,
    /// metod <c>null</c> qaytarır və <c>Margin</c>-ə heç nə yazılmır — yəni yeni layout
    /// keçidi doğmur.
    /// </para>
    /// </param>
    internal static Thickness? ComputeStretchMargin(
        Point offset, Size rootSize, Size ownSize, Thickness current = default)
    {
        // Sıfır ölçülü kök — hesablama mənasızdır.
        if (rootSize.Width <= 0 || rootSize.Height <= 0) return null;

        // ÖLÇÜLMƏMİŞ PƏRDƏ (0×0) — HESABLAMA APARILMIR.
        //
        // <b>Nə sınmışdı:</b> pərdə `Collapsed`-dən `Visible`-a keçəndə `IsVisibleChanged`
        // layout-dan ƏVVƏL atəşlənir və həmin an `ActualWidth/ActualHeight` hələ 0-dır.
        // Ölçülmüş real ekranda bu, `gapRight = 1266 − 280 − 0 = 986` verirdi, yəni
        // kənar `-280,-104,-986,-682` olurdu: pərdə 2212×1400-ə şişir və mərkəzi
        // pəncərə mərkəzindən 473px sağa, 307px aşağı sürüşürdü. İstifadəçi bunu
        // «yükləmə ikonu sağ aşağıdadır» kimi görürdü.
        //
        // Ölçülməmiş elementin yerini hesablamaq mümkün deyil — növbəti layout
        // keçidindəki `SizeChanged` onsuz da düzgün ölçü ilə yenidən çağırır.
        if (ownSize.Width <= 0 || ownSize.Height <= 0) return null;

        // Dörd tərəfdə qalan boşluq — pərdənin kənarı ilə kökün kənarı arasındakı məsafə.
        // Mənfi dəyər «pərdə həmin tərəfdən kökdən KƏNARA çıxıb» deməkdir.
        var gapLeft = offset.X;
        var gapTop = offset.Y;
        var gapRight = rootSize.Width - offset.X - ownSize.Width;
        var gapBottom = rootSize.Height - offset.Y - ownSize.Height;

        // SABİT NÖQTƏ: fərq yarım pikseldən azdırsa dəyişmirik. Bu yoxlama olmasa
        // `TransformToAncestor`-un sub-piksel nəticəsi hər layout keçidində mikroskopik
        // düzəliş yazar və dövrə heç vaxt dayanmazdı — düzəltdiyimiz donmanın eynisi.
        if (Math.Abs(gapLeft) < Tolerance && Math.Abs(gapTop) < Tolerance
            && Math.Abs(gapRight) < Tolerance && Math.Abs(gapBottom) < Tolerance) return null;

        // Hər tərəfdə qalan boşluğu CARİ kənardan çıxırıq — nəticə həmin boşluğu bağlayır.
        //
        // <b>`Math.Min(0, …)` NİYƏ VAR:</b> kənar heç vaxt MÜSBƏT olmamalıdır. Müsbət
        // kənar pərdəni öz yuvasının İÇİNƏ sıxardı, yəni onu kiçildib sürüşdürərdi.
        // Bu qayda əvvəlki «mənfi boşluq varsa ÜMUMİYYƏTLƏ toxunma» qoruyucusunu əvəz
        // edir və onun məqsədini (sürüşdürmə olmasın) qoruyur — LAKİN həddən artıq
        // genişlənmiş vəziyyətdən GERİ QAYITMAĞA icazə verir. Köhnə qoruyucu məhz bunu
        // bloklayırdı: 0×0 ilə yaranmış nəhəng kənar sonrakı keçiddə mənfi boşluq verir,
        // qoruyucu isə «toxunma» deyib pərdəni əbədi şişmiş saxlayırdı.
        var corrected = new Thickness(
            Math.Min(0, current.Left - gapLeft),
            Math.Min(0, current.Top - gapTop),
            Math.Min(0, current.Right - gapRight),
            Math.Min(0, current.Bottom - gapBottom));

        // Sıxma nəticəsində dəyər dəyişmirsə yazmırıq: pərdə kökdən HƏQİQƏTƏN böyükdür
        // (məs. kök çox kiçikdir) və edə biləcəyimiz bir şey yoxdur. Yazsaydıq hər
        // layout keçidində eyni dəyər təkrar təyin olunardı.
        return NearlyEqual(corrected, current) ? null : corrected;
    }

    private static bool NearlyEqual(Thickness a, Thickness b)
        => Math.Abs(a.Left - b.Left) < Tolerance
        && Math.Abs(a.Top - b.Top) < Tolerance
        && Math.Abs(a.Right - b.Right) < Tolerance
        && Math.Abs(a.Bottom - b.Bottom) < Tolerance;

    /// <summary>
    /// Yarım piksel — layout sabit nöqtəsinin tolerantlığı. WPF ölçüləri <c>double</c>-dur
    /// və DPI miqyaslanmasında sub-piksel qalıq normaldır; dəqiq bərabərlik tələb etmək
    /// dövrənin heç vaxt dayanmamasına aparardı.
    /// </summary>
    private const double Tolerance = 0.5;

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
