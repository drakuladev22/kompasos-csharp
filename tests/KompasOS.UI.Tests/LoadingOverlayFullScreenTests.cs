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

    /// <summary>
    /// Pərdə kökdən BÖYÜKdürsə toxunmuruq: müsbət kənar onu sürüşdürər və vəziyyəti
    /// PİSLƏŞDİRƏRDİ (indiki hal heç olmasa mərkəzdədir).
    /// </summary>
    [Theory]
    [InlineData(-5, 0, 900, 600, 900, 600)]      // sol offset mənfi
    [InlineData(0, -5, 900, 600, 900, 600)]      // üst offset mənfi
    [InlineData(0, 0, 900, 600, 950, 600)]       // pərdə enli
    [InlineData(0, 0, 900, 600, 900, 650)]       // pərdə hündür
    public void Kökdən_kənara_çıxan_hal_TOXUNULMUR(
        double x, double y, double rw, double rh, double ow, double oh)
    {
        Assert.Null(LoadingOverlay.ComputeStretchMargin(
            new Point(x, y), new Size(rw, rh), new Size(ow, oh)));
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

        Assert.Contains("Background=\"{DynamicResource Overlay.Scrim}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("GlassPanel", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Shadow.Lg", markup, StringComparison.Ordinal);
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
