using System;
using System.IO;
using System.Text;
using System.Windows;
using KompasOS.UI.Views.Shared;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// YÜKLƏMƏ PƏRDƏSİ TAM PƏNCƏRƏNİ ÖRTÜR — BÜTÜN EKRANLARDA.
///
/// <para>
/// <b>Nə sınmışdı:</b> overlay hər ekranın kök <c>Grid</c>-inin uşağıdır, o Grid
/// <c>Padding.Md</c> (16px) daşıyır, <c>MainWindow</c>-un məzmun <c>ContentControl</c>-u isə
/// <c>Padding.Lg</c> (24px) qoyur. Qara pərdə hər tərəfdən ~40px içəridə dayanır və
/// ətrafında haşiyə qalırdı. Bu, BİR ekranın deyil, yükləmə pərdəsi olan BÜTÜN ekranların
/// (32 ədəd) problemi idi — ona görə düzəliş də <see cref="LoadingOverlay"/>-in özündədir,
/// ekran-ekran deyil: 32 ayrı redaktədə biri unudulsa qüsur məhz orada qalardı və üstəlik
/// <c>ContentControl</c>-un padding-i onsuz da yerində qalardı.
/// </para>
/// </summary>
public class LoadingOverlayFullScreenTests
{
    /// <summary>
    /// ƏSAS HAL — `MainWindow`-un real ölçüləri: 24px məzmun padding-i + 16px ekran kənarı.
    /// Pərdə hər tərəfdən 40px mənfi kənar almalıdır.
    /// </summary>
    [Fact]
    public void İki_qat_girinti_tam_kompensasiya_olunur()
    {
        var m = LoadingOverlay.ComputeStretchMargin(
            offset: new Point(40, 40),
            rootSize: new Size(900, 600),
            ownSize: new Size(820, 520));

        Assert.NotNull(m);
        Assert.Equal(new Thickness(-40, -40, -40, -40), m!.Value);
    }

    /// <summary>
    /// QEYRİ-SİMMETRİK girinti də düzgün kompensasiya olunur — istifadəçinin şikayəti
    /// məhz «simmetrik qalmır» idi, yəni dörd tərəf AYRI-AYRI hesablanmalıdır.
    /// </summary>
    [Fact]
    public void Qeyri_simmetrik_girinti_dörd_tərəf_ayrıca_hesablanır()
    {
        var m = LoadingOverlay.ComputeStretchMargin(
            offset: new Point(10, 40),
            rootSize: new Size(900, 600),
            ownSize: new Size(870, 500));   // sağda 20, altda 60 qalır

        Assert.NotNull(m);
        Assert.Equal(new Thickness(-10, -40, -20, -60), m!.Value);
    }

    [Fact]
    public void Artıq_tam_örtürsə_kənar_tətbiq_edilmir()
    {
        // Sıfır Thickness qaytarmaq lazımsız layout dövrü yaradardı.
        var m = LoadingOverlay.ComputeStretchMargin(
            new Point(0, 0), new Size(900, 600), new Size(900, 600));

        Assert.Null(m);
    }

    // ─────────────── DONMA DÜZƏLİŞİ (2026-09-21) ───────────────

    /// <summary>
    /// SABİT NÖQTƏ — bu testin mövcudluq səbəbi donmanın ÖZÜDÜR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> kənar MÜTLƏQ hesablanırdı, yəni ölçmədən əvvəl <c>Margin</c>
    /// sıfırlanıb sinxron <c>UpdateLayout()</c> çağırılırdı. Nəticədə <c>SizeChanged</c> →
    /// sıfırla → layout → mənfi kənar → layout → <c>SizeChanged</c> dövrəsi yaranırdı və
    /// hər keçid bütün ata zəncirini <c>InvalidateAutomationAncestors</c> ilə gəzirdi.
    /// UI axını 6 saniyəyə qədər CPU-da qalırdı; pərdə 32 ekranda işlədildiyi üçün donma
    /// HƏR bölmədə təkrarlanırdı.
    /// </para>
    /// <para>
    /// İndi hesablama CARİ kənara nisbətəndir: pərdə artıq düz yerdədirsə nəticə
    /// <c>null</c>-dur, yəni <c>Margin</c>-ə heç nə yazılmır və dövrə dayanır.
    /// </para>
    /// </summary>
    [Fact]
    public void Tətbiq_edilmiş_kənar_ikinci_keçiddə_TƏKRAR_yazılmır()
    {
        // 1-ci keçid: kənar yoxdur, hər tərəfdən 40px girinti var.
        var first = LoadingOverlay.ComputeStretchMargin(
            offset: new Point(40, 40),
            rootSize: new Size(900, 600),
            ownSize: new Size(820, 520),
            current: default);

        Assert.Equal(new Thickness(-40, -40, -40, -40), first!.Value);

        // 2-ci keçid: birinci nəticə tətbiq olunub — pərdə artıq kökü tam örtür.
        // Nəticə `null` OLMALIDIR, əks halda yeni layout keçidi doğular və dövrə bağlanmaz.
        var second = LoadingOverlay.ComputeStretchMargin(
            offset: new Point(0, 0),
            rootSize: new Size(900, 600),
            ownSize: new Size(900, 600),
            current: first.Value);

        Assert.Null(second);
    }

    /// <summary>
    /// Kənar ARTIQ tətbiq olunmuş halda pəncərə böyüyürsə düzəliş cari kənara ƏLAVƏ olunur,
    /// sıfırdan hesablanmır. Mütləq hesablama burada kənarı itirib pərdəni sıçradardı.
    /// </summary>
    [Fact]
    public void Mövcud_kənarın_üstünə_düzəliş_əlavə_olunur()
    {
        // Kök 900→1000 böyüyüb: sağda 100px boşluq açılıb, qalan tərəflər yerindədir.
        var m = LoadingOverlay.ComputeStretchMargin(
            offset: new Point(0, 0),
            rootSize: new Size(1000, 600),
            ownSize: new Size(900, 600),
            current: new Thickness(-40, -40, -40, -40));

        Assert.NotNull(m);
        Assert.Equal(new Thickness(-40, -40, -140, -40), m!.Value);
    }

    /// <summary>
    /// Sub-piksel qalıq (DPI miqyaslanması) yeni yazı DOĞURMUR — yarım pikseldən kiçik
    /// fərq sabit nöqtə sayılır. Dəqiq bərabərlik tələb etsəydik, dövrə heç vaxt
    /// dayanmazdı və donma başqa formada qayıdardı.
    /// </summary>
    [Fact]
    public void Yarım_pikseldən_kiçik_fərq_yeni_layout_keçidi_doğurmur()
        => Assert.Null(LoadingOverlay.ComputeStretchMargin(
            offset: new Point(0.3, 0.2),
            rootSize: new Size(900, 600),
            ownSize: new Size(899.4, 599.5),
            current: new Thickness(-40, -40, -40, -40)));

    // ─────────── «YÜKLƏMƏ İKONU SAĞ-AŞAĞIDADIR» (2026-09-21) ───────────

    /// <summary>
    /// ÖLÇÜLMƏMİŞ PƏRDƏ HESABLANMIR — qüsurun KÖKÜ budur.
    ///
    /// <para>
    /// Pərdə <c>Collapsed</c>-dən <c>Visible</c>-a keçəndə <c>IsVisibleChanged</c>
    /// layout-dan ƏVVƏL atəşlənir və o an <c>ActualWidth/ActualHeight</c> hələ 0-dır.
    /// Ölçülmüş real ekranda (kök 1266×786, pərdə yuvası 280,104-də) bu,
    /// <c>gapRight = 1266 − 280 − 0 = 986</c> verirdi və kənar
    /// <c>-280,-104,-986,-682</c> olurdu: pərdə 2212×1400-ə şişir, mərkəzi isə
    /// pəncərə mərkəzindən 473px sağa, 307px aşağı sürüşürdü.
    /// </para>
    /// </summary>
    [Fact]
    public void Ölçülməmiş_pərdə_üçün_kənar_hesablanmır()
        => Assert.Null(LoadingOverlay.ComputeStretchMargin(
            offset: new Point(280, 104),
            rootSize: new Size(1266, 786),
            ownSize: new Size(0, 0),
            current: default));

    /// <summary>
    /// ŞİŞMİŞ VƏZİYYƏTDƏN GERİ QAYIDIŞ — qüsurun İKİNCİ yarısı.
    ///
    /// <para>
    /// Yuxarıdakı səhv kənar bir dəfə tətbiq olunandan sonra pərdə kökdən böyük olur və
    /// boşluqlar MƏNFİ çıxır. Köhnə «mənfi boşluq → toxunma» qoruyucusu düzəlişi
    /// bloklayırdı, yəni pərdə əbədi şişmiş qalırdı. İndi düzəliş aparılır və nəticə
    /// məhz doğru uzanmadır.
    /// </para>
    /// </summary>
    [Fact]
    public void Şişmiş_vəziyyətdən_düzgün_uzanmaya_qayıdır()
    {
        var m = LoadingOverlay.ComputeStretchMargin(
            offset: new Point(0, 0),
            rootSize: new Size(1266, 786),
            ownSize: new Size(2212, 1400),
            current: new Thickness(-280, -104, -986, -682));

        Assert.NotNull(m);
        Assert.Equal(new Thickness(-280, -104, -40, -68), m!.Value);
    }

    /// <summary>
    /// Düzəlişdən sonrakı keçid sabit nöqtədir: pərdə kökü tam örtür, yeni yazı yoxdur.
    /// Bu olmasa 1-ci və 2-ci addım arasında ossilyasiya yaranardı.
    /// </summary>
    [Fact]
    public void Düzəlişdən_sonra_növbəti_keçiddə_yazı_olmur()
        => Assert.Null(LoadingOverlay.ComputeStretchMargin(
            offset: new Point(0, 0),
            rootSize: new Size(1266, 786),
            ownSize: new Size(1266, 786),
            current: new Thickness(-280, -104, -40, -68)));

    /// <summary>
    /// <b>QAPI:</b> <c>StretchToWindow</c> layout hadisəsinin İÇİNDƏN sinxron
    /// <c>UpdateLayout()</c> çağırmır. Məhz həmin çağırış UI axınını dondururdu; kimsə onu
    /// «ölçmə təmiz olsun deyə» geri qaytarsa, bu test sınır.
    /// </summary>
    [Fact]
    public void Layout_hadisəsinin_içindən_UpdateLayout_çağırılmır()
    {
        // Şərhlər çıxarılır: faylın öz izahatı qüsuru danışır və orada `UpdateLayout()`
        // adı keçir. Xam mətnə baxan test sənədi cəzalandırardı.
        var code = WithoutComments(File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Views", "Shared", "LoadingOverlay.xaml.cs"),
            Encoding.UTF8));

        Assert.DoesNotContain("UpdateLayout()", code, StringComparison.Ordinal);
    }

    private static string WithoutComments(string source)
    {
        var withoutBlocks = System.Text.RegularExpressions.Regex.Replace(
            source, @"/\*.*?\*/", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(
            withoutBlocks, @"//[^\r\n]*", string.Empty);
    }

    /// <summary>
    /// Pərdə kökdən BÖYÜKdürsə və kənarı sıxmaqla vəziyyət YAXŞILAŞMIRSA toxunmuruq —
    /// müsbət kənar onu öz yuvasının içinə sıxıb sürüşdürərdi.
    ///
    /// <para>
    /// <b>Qayda 2026-09-21-də dəqiqləşdirildi.</b> Əvvəl şərt «hər hansı boşluq mənfidirsə
    /// ÜMUMİYYƏTLƏ toxunma» idi. Həmin blanket qoruyucu şişmiş vəziyyətdən GERİ QAYITMAĞI
    /// da bloklayırdı: 0×0 ölçü ilə yaranmış nəhəng kənar sonrakı keçiddə mənfi boşluq
    /// verirdi, qoruyucu «toxunma» deyirdi və pərdə əbədi şişmiş qalırdı (yükləmə ikonu
    /// sağ-aşağıda). İndi qoruyucu <c>Math.Min(0, …)</c> sıxmasıdır: kənar heç vaxt
    /// müsbət olmur, yəni sürüşdürmə mümkün deyil, lakin geri qayıtmaq mümkündür.
    /// Aşağıdakı hallarda sıxma nəticəni dəyişmir, ona görə nəticə yenə <c>null</c>-dur.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(0, 0, 900, 600, 950, 600)]       // pərdə enli — sıxma heç nə dəyişmir
    [InlineData(0, 0, 900, 600, 900, 650)]       // pərdə hündür — eyni
    public void Sıxmaqla_yaxşılaşmayan_hal_TOXUNULMUR(
        double x, double y, double rw, double rh, double ow, double oh)
    {
        Assert.Null(LoadingOverlay.ComputeStretchMargin(
            new Point(x, y), new Size(rw, rh), new Size(ow, oh)));
    }

    /// <summary>
    /// Pərdə bir tərəfdən kökdən kənara çıxıbsa, ƏKS tərəfdəki boşluq İNDİ bağlanır —
    /// əvvəl bu hal tamamilə «toxunulmaz» sayılırdı və pərdə örtməyən halda qalırdı.
    /// Kənar yenə müsbətə çevrilmir, yəni pərdə sürüşmür.
    /// </summary>
    [Theory]
    [InlineData(-5, 0, 900, 600, 900, 600, 0, 0, -5, 0)]   // solda 5 çıxıb → sağda 5 bağlanır
    [InlineData(0, -5, 900, 600, 900, 600, 0, 0, 0, -5)]   // üstdə 5 çıxıb → altda 5 bağlanır
    public void Bir_tərəfdən_kənara_çıxsa_da_digər_tərəf_bağlanır(
        double x, double y, double rw, double rh, double ow, double oh,
        double ml, double mt, double mr, double mb)
    {
        var m = LoadingOverlay.ComputeStretchMargin(
            new Point(x, y), new Size(rw, rh), new Size(ow, oh));

        Assert.NotNull(m);
        Assert.Equal(new Thickness(ml, mt, mr, mb), m!.Value);
    }

    [Fact]
    public void Ölçülməmiş_kök_hesablanmır()
    {
        Assert.Null(LoadingOverlay.ComputeStretchMargin(
            new Point(0, 0), new Size(0, 0), new Size(0, 0)));
    }

    /// <summary>
    /// WIRING: hesablama görünəndə çağırılır, gizlənəndə kənar SIFIRLANIR və ölçü
    /// dəyişəndə yenidən hesablanır. Gizli halda mənfi kənar qalsaydı, layout
    /// hesablamaları yanlış sahə ilə aparılardı.
    /// </summary>
    [Fact]
    public void Wiring_yerindədir()
    {
        var src = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Views", "Shared", "LoadingOverlay.xaml.cs"),
            Encoding.UTF8);

        Assert.Contains("IsVisibleChanged", src, StringComparison.Ordinal);
        Assert.Contains("SizeChanged", src, StringComparison.Ordinal);
        Assert.Contains("TransformToAncestor", src, StringComparison.Ordinal);
        Assert.Contains("else Margin = new Thickness(0);", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pərdə HƏLƏ DƏ tam sahəni dolduran fon daşıyır. Kart 2026-09-20-də götürülmüşdü;
    /// kimsə onu geri qaytarsa, mənfi kənar «böyük qara qutu» yaradardı — yəni bu iki
    /// qərar bir-birindən ASILIDIR və birlikdə yoxlanılmalıdır.
    /// </summary>
    [Fact]
    public void Pərdə_kart_deyil_tam_sahə_fonudur()
    {
        var xaml = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Views", "Shared", "LoadingOverlay.xaml"),
            Encoding.UTF8);

        // XML ŞƏRHLƏRİ ÇIXARILIR: faylın öz izahatı kartın NİYƏ götürüldüyünü danışır və
        // orada «GlassPanel»/«Shadow.Lg» adları keçir. Şərhə baxan test qüsuru yox,
        // sənədi cəzalandırardı.
        var markup = System.Text.RegularExpressions.Regex.Replace(
            xaml, "<!--.*?-->", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline);

        // Pərdə TAM SAHƏ fonudur — kart deyil.
        Assert.DoesNotContain("GlassPanel", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Shadow.Lg", markup, StringComparison.Ordinal);

        // 2026-09-21: fon OPAQ oldu. Əvvəl `Overlay.Scrim` (#B3 qara / #99) idi və
        // yükləmə zamanı ekranın üstünə boz-qara yarı-şəffaf pərdə düşürdü — altdakı
        // interfeys yarı görünür, nəticə «çirkli» çıxırdı. Yarı-şəffaflığın yeganə
        // faydası «altda nə var» sualına cavab vermək idi, halbuki yükləmə anında
        // həmin məzmun onsuz da köhnədir.
        Assert.Contains("Background=\"{DynamicResource Bg.Content}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Overlay.Scrim", markup, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
