using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 3 (yenilənmiş prompt) — liveness detection.
/// MiniFASNet (Silent-Face-Anti-Spoofing) ONNX modeli üzərində qurulub.
/// Çoxlu-kadr birləşməsi <see cref="ScoreSequence"/>-də: təkbaşına bir kadr yetməz —
/// SPEC-in "photo attack" müdafiəsi çoxlu kadr üzərindən orta bal tələb edir.
/// </summary>
public sealed class AntiSpoofingService : IDisposable
{
    private readonly ILogger<AntiSpoofingService> _log;
    private readonly InferenceSession? _model;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Modelin gözlədiyi kvadrat giriş ölçüsü — MODELDƏN oxunur, sabit yazılmır.
    ///
    /// <para>
    /// <b>Niyə:</b> qəbul edilən fayllar fərqli ölçülərdədir — <c>…_128.onnx</c> 128×128,
    /// <c>2.7_80x80_MiniFASNetV2.onnx</c> isə 80×80. Kod 80-i sabit yazsaydı, 128-lik model
    /// düşəndə tensor forması uyğun gəlməzdi: ya açıq istisna, ya da — daha pisi — səssizcə
    /// mənasız bal. Hər iki halda operator faylı «düzgün» yerə qoyub nəticə ala bilməzdi.
    /// </para>
    /// </summary>
    private readonly int _inputSide = DefaultInputSide;

    /// <summary>Metadata oxuna bilmirsə istifadə olunan ölçü (MiniFASNet klassik variantı).</summary>
    internal const int DefaultInputSide = 80;

    public bool IsReady => _model is not null;

    /// <summary>
    /// Qəbul edilən model adları — ilk tapılan işlədilir. MiniFASNet müxtəlif buraxılışlarda
    /// fərqli adlanır; tək bir ad tələb etmək operatoru faylı əl ilə adlandırmağa məcbur
    /// edirdi (eyni tələ <see cref="FaceEncoder"/>-də də vardı — bax həmin sinif).
    /// </summary>
    internal static readonly string[] ModelFileNames =
    {
        "anti_spoofing_v2.onnx",                  // bu layihənin gözlədiyi ad
        "AntiSpoofing_bin_1.5_128.onnx",          // MiniFASNet rəsmi buraxılışı
        "2.7_80x80_MiniFASNetV2.onnx",            // Silent-Face-Anti-Spoofing
        "4_0_0_80x80_MiniFASNetV1SE.onnx",
    };

    public AntiSpoofingService(ILogger<AntiSpoofingService> log, string modelsDirectory)
    {
        _log = log;

        var path = FaceEncoder.FindFirst(modelsDirectory, ModelFileNames);

        try
        {
            if (path is null)
            {
                // Bu, FUNKSİYANI DAYANDIRMIR: canlılıq yoxlaması olmadan üz tanıma
                // işləyir, yalnız `NotApplicable` qayıdır (möhtəşəm deqradasiya).
                _log.LogWarning(
                    "AntiSpoofing modeli yoxdur ({Dir}). Qəbul edilən adlar: {Names}. "
                    + "Canlılıq yoxlaması söndürülüb — üz tanıma işləməyə davam edir.",
                    modelsDirectory, string.Join(", ", ModelFileNames));
                return;
            }
            _model = new InferenceSession(path);
            _inputSide = ResolveInputSide(_model);
            _log.LogInformation(
                "AntiSpoofing hazırdır: {File} ({Side}×{Side} giriş).",
                Path.GetFileName(path), _inputSide, _inputSide);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "AntiSpoofing yükləmə xətası");
        }
    }

    /// <summary>
    /// Tək bir kadrda liveness balı (0..1). MiniFASNet standart pipeline: mərkəzi kvadrat →
    /// 80x80 BGR → piksel/255 → NCHW → softmax → real sinifin ehtimalı.
    /// </summary>
    /// <remarks>
    /// Silent-Face-Anti-Spoofing modeli 2 sinif çıxışı verir: [fake, real]. Softmax tətbiq
    /// edib real ehtimalı qaytarırıq. `MinLivenessScore` (default 0.75) həddi ilə müqayisə
    /// use-case tərəfindən edilir.
    /// </remarks>
    public double ScoreFrame(CameraFrame frame)
    {
        if (!IsReady || _model is null) return 0.0;
        _gate.Wait();
        try
        {
            var tensor = PreprocessForMiniFasNet(frame);
            var inputName = _model.InputMetadata.Keys.First();
            using var results = _model.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) });
            var logits = results.First().AsEnumerable<float>().ToArray();
            return ExtractRealProbability(logits);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "AntiSpoofing inference xətası");
            return 0.0;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Modelin giriş formasından kvadrat tərəfi çıxarır (<c>[1,3,H,W]</c>).
    /// Ölçü dinamikdirsə (<c>-1</c>) və ya forma gözlənilməzdirsə
    /// <see cref="DefaultInputSide"/> qalır — uydurma ölçü ilə inference etməkdənsə
    /// bilinən defolta qayıtmaq dürüstdür.
    /// </summary>
    internal static int ResolveInputSide(InferenceSession model)
    {
        try
        {
            var dims = model.InputMetadata.Values.FirstOrDefault()?.Dimensions;
            if (dims is { Length: 4 })
            {
                var h = dims[2];
                var w = dims[3];
                if (h > 0 && h == w) return h;
            }
        }
        catch (Exception)
        {
            // Metadata oxunmadı — defolt qalır. Model onsuz da yüklənib.
        }
        return DefaultInputSide;
    }

    private DenseTensor<float> PreprocessForMiniFasNet(CameraFrame frame)
    {
        using var bgra = new Mat(frame.Height, frame.Width, MatType.CV_8UC4);
        // Bax FaceEncoder-dəki eyni qeyd: native bufer ölçüsü qədər köçürülür,
        // `frame.Bgra.Length` deyil — əks halda native heap pozuntusu baş verir.
        System.Runtime.InteropServices.Marshal.Copy(frame.Bgra, 0, bgra.Data, frame.ExpectedByteCount);
        using var bgr = new Mat();
        Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);

        var side = Math.Min(bgr.Cols, bgr.Rows);
        var x0 = (bgr.Cols - side) / 2;
        var y0 = (bgr.Rows - side) / 2;
        using var square = new Mat(bgr, new Rect(x0, y0, side, side));

        using var resized = new Mat();
        // Ölçü MODELDƏN gəlir (bax `_inputSide`) — sabit 80 yazmaq 128-lik modeli sındırardı.
        Cv2.Resize(square, resized, new Size(_inputSide, _inputSide), interpolation: InterpolationFlags.Linear);

        // MiniFASNet: NCHW, BGR, piksel/255.0.
        var t = new DenseTensor<float>(new[] { 1, 3, _inputSide, _inputSide });
        for (var y = 0; y < _inputSide; y++)
        for (var x = 0; x < _inputSide; x++)
        {
            var px = resized.At<Vec3b>(y, x);
            t[0, 0, y, x] = px.Item0 / 255f;
            t[0, 1, y, x] = px.Item1 / 255f;
            t[0, 2, y, x] = px.Item2 / 255f;
        }
        return t;
    }

    private static double ExtractRealProbability(float[] logits)
    {
        // TƏHLÜKƏSİZLİK FIX: əvvəl softmax YALNIZ logits[0] və logits[1] üzərində
        // hesablanırdı. MiniFASNet modelləri 3 sinifli olur ([fake, real, spoof2]) və
        // üçüncü sinif məxrəcə daxil edilmədikdə nəticə şişirdilir:
        // [0.5, 2.0, 3.0] → düzgün P(real)=0.254 (rədd), köhnə kod 0.817 (QƏBUL).
        // İndi məxrəc bütün siniflər üzərindən hesablanır.
        if (logits.Length < 2) return 0.0;

        var max = logits[0];
        for (var i = 1; i < logits.Length; i++)
            if (logits[i] > max) max = logits[i];

        double sum = 0;
        for (var i = 0; i < logits.Length; i++)
            sum += Math.Exp(logits[i] - max);

        var real = Math.Exp(logits[1] - max); // real sinif indeksi 1
        return real / (sum + 1e-9);
    }

    /// <summary>
    /// Çoxlu-kadr birləşməsi (SPEC bənd 12 — "photo attack"-a qarşı).
    /// <para>
    /// <b>TƏHLÜKƏSİZLİK FIX:</b> əvvəl kadrların ORTALAMASI götürülürdü. Bu, photo
    /// attack-ı məhz keçirirdi: hücumçu ilk kadrda hədəfin fotosunu (0.30), sonrakı
    /// iki kadrda öz canlı üzünü (0.99, 0.99) göstərir → ortalama 0.76 > 0.75 həddi
    /// keçir. İndi ƏN AŞAĞI bal götürülür — hər kadr müstəqil olaraq canlı olmalıdır.
    /// </para>
    /// </summary>
    public double ScoreSequence(System.Collections.Generic.IReadOnlyList<CameraFrame> frames)
    {
        if (frames.Count == 0 || !IsReady) return 0.0;
        var min = double.MaxValue;
        foreach (var f in frames)
        {
            var s = ScoreFrame(f);
            if (s < min) min = s;
        }
        return min;
    }

    public void Dispose()
    {
        _model?.Dispose();
        _gate.Dispose();
    }
}
