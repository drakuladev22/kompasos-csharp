using System;
using System.IO;
using System.Linq;
using System.Text;
using KompasOS.Infrastructure.FaceControl;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// ÜZ MODELLƏRİ REAL PAYLANAN ADLARLA TAPILIR.
///
/// <para>
/// <b>Nə sınmışdı:</b> kod YALNIZ <c>retinaface_r50.onnx</c> və <c>arcface_r100.onnx</c>
/// adlarını axtarırdı. InsightFace belə adlı fayl PAYLAMIR — rəsmi buraxılışda yalnız
/// paketlər var (<c>buffalo_l.zip</c> və s.) və onların içindəki modellər
/// <c>det_10g.onnx</c> / <c>w600k_r50.onnx</c> adlanır. Nəticə: istifadəçi modelləri
/// düzgün yerə qoysa BELƏ proqram «kamera və onnx modelləri yoxdur» deyirdi, çünki
/// gözlədiyi ad heç vaxt mövcud olmurdu. Repodakı README isə həmin olmayan fayllara
/// iki yükləmə linki verirdi — hər ikisi 404.
/// </para>
///
/// <para>
/// <b>Niyə bu testlər fayl adlarını sadəcə təkrarlamır:</b> «siyahıda X var» yoxlaması
/// tavtologiyadır. Ona görə əsas test <see cref="FaceEncoder.FindFirst"/>-u HƏQİQİ
/// qovluqda işlədir — yəni kəşf məntiqinin özü sınanır. ONNX runtime və 300 MB model
/// lazım deyil: fayl adı kifayətdir, çünki tapılma addımı yükləmədən ƏVVƏLDİR.
/// </para>
/// </summary>
public sealed class FaceModelFileNameTests : IDisposable
{
    private readonly string _dir;

    public FaceModelFileNameTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-face-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* temp təmizliyi testin nəticəsinə təsir etməməlidir */ }
    }

    private string Touch(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, Array.Empty<byte>());
        return p;
    }

    [Fact]
    public void Buffalo_l_paketindan_cixan_adlar_TAPILIR()
    {
        // Məhz bu iki ad istifadəçinin qovluğuna düşür (buffalo_l.zip açıldıqda).
        var det = Touch("det_10g.onnx");
        var emb = Touch("w600k_r50.onnx");

        Assert.Equal(det, FaceEncoder.FindFirst(_dir, FaceEncoder.DetectorFileNames));
        Assert.Equal(emb, FaceEncoder.FindFirst(_dir, FaceEncoder.EmbedderFileNames));
    }

    [Fact]
    public void Yungul_buffalo_s_adlari_da_TAPILIR()
    {
        // Zəif maşınlarda buffalo_s işlədilir — o da dəstəklənməlidir, yoxsa istifadəçi
        // 275 MB paketə məcbur qalar.
        var det = Touch("det_2.5g.onnx");
        var emb = Touch("w600k_mbf.onnx");

        Assert.Equal(det, FaceEncoder.FindFirst(_dir, FaceEncoder.DetectorFileNames));
        Assert.Equal(emb, FaceEncoder.FindFirst(_dir, FaceEncoder.EmbedderFileNames));
    }

    [Fact]
    public void Kohne_adlar_hele_de_ISLEYIR()
    {
        // Kimsə faylı əvvəlki sənədə əsasən əl ilə adlandırıbsa, quraşdırması SINMAMALIDIR.
        var det = Touch("retinaface_r50.onnx");
        var emb = Touch("arcface_r100.onnx");

        Assert.Equal(det, FaceEncoder.FindFirst(_dir, FaceEncoder.DetectorFileNames));
        Assert.Equal(emb, FaceEncoder.FindFirst(_dir, FaceEncoder.EmbedderFileNames));
    }

    [Fact]
    public void Iki_model_varsa_siyahidaki_BIRINCI_secilir()
    {
        // Sıra təsadüfi deyil: `det_10g` (buffalo_l) `det_2.5g`-dən dəqiqdir. Hər ikisi
        // qovluqdadırsa daha dəqiq olan seçilməlidir — əks halda istifadəçi güclü modeli
        // yükləyib zəifini işlədərdi və səbəbini heç vaxt görməzdi.
        Touch("det_2.5g.onnx");
        var strong = Touch("det_10g.onnx");

        Assert.Equal(strong, FaceEncoder.FindFirst(_dir, FaceEncoder.DetectorFileNames));

        Touch("w600k_mbf.onnx");
        var strongEmb = Touch("w600k_r50.onnx");
        Assert.Equal(strongEmb, FaceEncoder.FindFirst(_dir, FaceEncoder.EmbedderFileNames));
    }

    [Fact]
    public void Aidiyyati_olmayan_onnx_fayli_model_kimi_QEBUL_EDILMIR()
    {
        // buffalo_l.zip içində `1k3d68`, `2d106det`, `genderage` da var. Onlar başqa
        // giriş/çıxış formasına malikdir — «qovluqda ilk .onnx-i götür» yanaşması
        // inference-i səssiz şəkildə zibil nəticə verməyə aparardı.
        Touch("1k3d68.onnx");
        Touch("2d106det.onnx");
        Touch("genderage.onnx");

        Assert.Null(FaceEncoder.FindFirst(_dir, FaceEncoder.DetectorFileNames));
        Assert.Null(FaceEncoder.FindFirst(_dir, FaceEncoder.EmbedderFileNames));
    }

    [Fact]
    public void Bos_qovluq_null_qaytarir_istisna_ATMIR()
    {
        // Möhtəşəm deqradasiya yolu: model yoxdursa `IsReady=false`, çökmə YOX.
        Assert.Null(FaceEncoder.FindFirst(_dir, FaceEncoder.DetectorFileNames));
        Assert.Null(FaceEncoder.FindFirst(_dir, FaceEncoder.EmbedderFileNames));
        Assert.Null(FaceEncoder.FindFirst(_dir, AntiSpoofingService.ModelFileNames));
    }

    [Fact]
    public void Olmayan_qovluq_da_cokme_vermir()
    {
        // İlk işə salmada `Assets/models` ümumiyyətlə mövcud olmaya bilər.
        var missing = Path.Combine(_dir, "yoxdur", "hele-de-yoxdur");
        Assert.Null(FaceEncoder.FindFirst(missing, FaceEncoder.DetectorFileNames));
    }

    [Fact]
    public void Canlilik_modeli_de_bir_nece_adi_qebul_edir()
    {
        var p = Touch("2.7_80x80_MiniFASNetV2.onnx");
        Assert.Equal(p, FaceEncoder.FindFirst(_dir, AntiSpoofingService.ModelFileNames));
    }

    [Fact]
    public void Siyahilar_kesismir()
    {
        // Eyni ad həm aşkarlama, həm embedding siyahısında olsaydı, bir fayl iki
        // müxtəlif rolda yüklənərdi və səhv tamamilə səssiz olardı.
        var overlap = FaceEncoder.DetectorFileNames
            .Intersect(FaceEncoder.EmbedderFileNames, StringComparer.OrdinalIgnoreCase)
            .Concat(FaceEncoder.DetectorFileNames.Intersect(
                AntiSpoofingService.ModelFileNames, StringComparer.OrdinalIgnoreCase))
            .ToList();

        Assert.True(overlap.Count == 0,
            "Model siyahıları kəsişir: " + string.Join(", ", overlap));
    }

    /// <summary>
    /// SƏNƏD KODDAN GERİ QALMIR. Bu sinifdə ən dəyərli test budur: əvvəlki sənəd məhz
    /// buna görə istifadəçini saatlarla azdırmışdı (olmayan fayl adları + ölü linklər).
    /// </summary>
    [Fact]
    public void README_qebul_edilen_HER_adi_sadalayir()
    {
        var readme = ReadModelsReadme();

        foreach (var name in FaceEncoder.DetectorFileNames
                     .Concat(FaceEncoder.EmbedderFileNames)
                     .Concat(AntiSpoofingService.ModelFileNames))
        {
            Assert.True(readme.Contains(name, StringComparison.Ordinal),
                $"`{name}` kodda qəbul edilir, amma README-də yoxdur — istifadəçi onu " +
                "işlədə biləcəyini bilməz.");
        }
    }

    [Fact]
    public void README_olu_yukleme_linklerini_TEKRAR_GETIRMIR()
    {
        var readme = ReadModelsReadme();

        // Bu iki URL yoxlanılıb: ikisi də 404 qaytarır və belə fayl heç vaxt paylanmayıb.
        // Hər hansı gələcək redaktə onları geri gətirsə, test dərhal sınmalıdır.
        Assert.DoesNotContain("download/v0.7/retinaface_r50.onnx", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("download/v0.7/arcface_r100.onnx", readme, StringComparison.Ordinal);

        // Əvəzində real paket adı göstərilməlidir.
        Assert.Contains("buffalo_l.zip", readme, StringComparison.Ordinal);
    }

    private static string ReadModelsReadme() =>
        File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Assets", "models", "README.md"),
            Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
