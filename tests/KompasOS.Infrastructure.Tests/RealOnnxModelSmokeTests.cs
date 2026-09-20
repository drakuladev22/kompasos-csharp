using System;
using System.IO;
using KompasOS.Infrastructure.FaceControl;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// REAL ONNX MODELLƏRİ İLƏ UÇTAN-UCA YOXLAMA (modellər varsa).
///
/// <para>
/// <see cref="FaceModelFileNameTests"/> yalnız fayl KƏŞFİNİ sınayır — boş fayl da
/// keçərdi. Bu sinif isə modeli HƏQİQƏTƏN ONNX Runtime-a yükləyir və sintetik kadrdan
/// embedding çıxarır. Yəni «ad düzəldi, amma model uyğun deyil» halı da tutulur:
/// <c>w600k_r50.onnx</c>-in girişi 112×112 / çıxışı 512 olmasaydı, preprocessing
/// (<c>(piksel−127.5)/127.5</c>, NCHW, BGR) səssizcə zibil vektor verərdi.
/// </para>
///
/// <para>
/// <b>Model yoxdursa test ATLANIR (uğur sayılır).</b> Fayllar repoda saxlanmır
/// (~180 MB + InsightFace lisenziyası), ona görə CI-də bu yol boş keçir. Layihədə
/// `SkippableFact` paketi yoxdur — konvensiya erkən `return`-dur (bax `Requires=`
/// trait-li digər testlər).
/// </para>
/// </summary>
[Trait("Requires", "FaceModels")]
public sealed class RealOnnxModelSmokeTests
{
    /// <summary>
    /// Mənbə ağacındakı model qovluğu. Quraşdırılmış nüsxə üçün yol fərqlidir
    /// (<c>&lt;install&gt;\Assets\models</c>) — burada mənbə yoxlanılır, çünki
    /// build çıxışına məhz oradan kopyalanır (bax <c>KompasOS.UI.csproj</c>).
    /// </summary>
    private static string ModelsDir() =>
        Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Assets", "models");

    private static bool ModelsPresent() =>
        FaceEncoder.FindFirst(ModelsDir(), FaceEncoder.DetectorFileNames) is not null &&
        FaceEncoder.FindFirst(ModelsDir(), FaceEncoder.EmbedderFileNames) is not null;

    [Fact]
    public void Modeller_varsa_FaceEncoder_HAZIR_olur()
    {
        if (!ModelsPresent()) return;

        using var enc = new FaceEncoder(NullLogger<FaceEncoder>.Instance, ModelsDir());

        Assert.True(enc.IsReady,
            "Model faylları qovluqdadır, amma ONNX Runtime onları yükləyə bilmədi — " +
            "fayl zədəli və ya uyğunsuz ola bilər.");
    }

    [Fact]
    public void Real_model_512_olculu_normallasdirilmis_vektor_verir()
    {
        if (!ModelsPresent()) return;

        using var enc = new FaceEncoder(NullLogger<FaceEncoder>.Instance, ModelsDir());
        if (!enc.IsReady) return;

        var v = enc.Encode(SyntheticFrame(640, 480, seed: 7));

        Assert.NotNull(v);
        // ArcFace ailəsinin çıxışı 512-dir. Başqa ölçü = səhv model tipi seçilib.
        Assert.Equal(512, v!.Length);

        // L2Normalize-dan sonra norm 1 olmalıdır; olmasa kosinus həddi (0.60) mənasını itirir.
        double sq = 0;
        foreach (var x in v) sq += x * x;
        Assert.InRange(Math.Sqrt(sq), 0.999, 1.001);

        // Hamısı sıfır olmamalıdır — «işləyir» görünüb boş vektor qaytaran hal ən
        // təhlükəlisidir: kosinus oxşarlığı hamı üçün eyni çıxar və hər kəs bir-birinə
        // uyğun gələrdi.
        var allZero = true;
        foreach (var x in v) if (x != 0f) { allZero = false; break; }
        Assert.False(allZero, "Embedding tamamilə sıfırdır — model faktiki olaraq işləmir.");
    }

    [Fact]
    public void Ferqli_giris_FERQLI_vektor_verir()
    {
        if (!ModelsPresent()) return;

        using var enc = new FaceEncoder(NullLogger<FaceEncoder>.Instance, ModelsDir());
        if (!enc.IsReady) return;

        var a = enc.Encode(SyntheticFrame(320, 240, seed: 1));
        var b = enc.Encode(SyntheticFrame(320, 240, seed: 2));
        Assert.NotNull(a);
        Assert.NotNull(b);

        // Sabit (giriş-dən asılı olmayan) çıxış model qrafının qoparıldığını göstərərdi:
        // onda HƏR KƏS bir-biri ilə 1.00 uyğunluq verər və üz yoxlaması tamamilə açılardı.
        Assert.True(FaceEncoder.CosineSimilarity(a!, b!) < 0.999,
            "İki fərqli şəkil eyni vektor verdi — model girişi nəzərə almır.");
    }

    [Fact]
    public void Eyni_giris_EYNI_vektor_verir()
    {
        if (!ModelsPresent()) return;

        using var enc = new FaceEncoder(NullLogger<FaceEncoder>.Instance, ModelsDir());
        if (!enc.IsReady) return;

        // Determinizm: eyni kadr iki dəfə eyni nəticə verməlidir, yoxsa eyni adam
        // növbəti girişdə tanınmazdı (təsadüfi rədd = istifadəçi üçün «bəzən işləmir»).
        var a = enc.Encode(SyntheticFrame(320, 240, seed: 42));
        var b = enc.Encode(SyntheticFrame(320, 240, seed: 42));
        Assert.NotNull(a);
        Assert.NotNull(b);

        Assert.True(FaceEncoder.CosineSimilarity(a!, b!) > 0.9999,
            "Eyni giriş fərqli vektor verdi — inference deterministik deyil.");
    }

    /// <summary>
    /// CANLILIQ MODELİ REAL KADRDA İŞLƏYİR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> model yox idi, <c>ScoreSequence</c> isə 0.00 qaytarırdı —
    /// çağıran bunu «saxta üz» kimi oxuyub qeydiyyatı RƏDD edirdi
    /// (<c>liveness aşağı 0.00 &lt; 0.75</c>). Üstəlik kod giriş ölçüsünü 80×80 sabit
    /// yazırdı, faktiki fayl isə 128×128-dir: modeli qovluğa qoymaq TƏK BAŞINA kifayət
    /// etməzdi — tensor forması uyğun gəlməzdi.
    /// </para>
    /// <para>
    /// Bal həqiqi üz tələb etmir — yoxlanan şey qrafın işləməsi və nəticənin
    /// <c>[0,1]</c> aralığında olmasıdır.
    /// </para>
    /// </summary>
    [Fact]
    public void Real_canlilik_modeli_kadri_qiymetlendirir()
    {
        if (FaceEncoder.FindFirst(ModelsDir(), AntiSpoofingService.ModelFileNames) is null) return;

        using var svc = new AntiSpoofingService(NullLogger<AntiSpoofingService>.Instance, ModelsDir());
        Assert.True(svc.IsReady, "Model qovluqdadır, amma yüklənmədi — fayl zədəli ola bilər.");

        var score = svc.ScoreFrame(SyntheticFrame(320, 240, seed: 3));

        Assert.False(double.IsNaN(score));
        Assert.InRange(score, 0.0, 1.0);
    }

    /// <summary>
    /// Çoxlu-kadr birləşməsi ƏN AŞAĞI balı götürür (photo-attack müdafiəsi) — nəticə
    /// ayrı-ayrı kadrların minimumundan böyük OLA BİLMƏZ.
    /// </summary>
    [Fact]
    public void Canlilik_ardicilligi_en_asagi_bali_goturur()
    {
        if (FaceEncoder.FindFirst(ModelsDir(), AntiSpoofingService.ModelFileNames) is null) return;

        using var svc = new AntiSpoofingService(NullLogger<AntiSpoofingService>.Instance, ModelsDir());
        if (!svc.IsReady) return;

        var a = SyntheticFrame(320, 240, seed: 11);
        var b = SyntheticFrame(320, 240, seed: 12);

        var min = Math.Min(svc.ScoreFrame(a), svc.ScoreFrame(b));
        var seq = svc.ScoreSequence(new[] { a, b });

        Assert.InRange(seq, min - 1e-6, min + 1e-6);
    }

    /// <summary>Təkrarlana bilən psevdo-təsadüfi BGRA kadr (real üz LAZIM DEYİL —
    /// yoxlanan şey qrafın işləməsi və çıxış formasıdır, tanıma dəqiqliyi deyil).</summary>
    private static CameraFrame SyntheticFrame(int w, int h, int seed)
    {
        var buf = new byte[w * h * 4];
        var rnd = new Random(seed);
        rnd.NextBytes(buf);
        return new CameraFrame(w, h, buf);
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
