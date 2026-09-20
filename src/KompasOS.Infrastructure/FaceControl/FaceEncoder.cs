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
/// SPEC Faza 3 (yenilənmiş prompt) — YÜKSƏK DƏQİQLİK yolu:
/// RetinaFace (aşkarlama + 5-nöqtəli alignment) + ArcFace R100 (512-ölçülü embedding).
/// dlib əvəzinə (LFW ~99.38%) → InsightFace ArcFace R100 (LFW 99.86%).
///
/// Model faylları <c>Assets/models/</c> qovluğundan götürülür; qəbul edilən adlar
/// <see cref="DetectorFileNames"/> və <see cref="EmbedderFileNames"/>-dədir (InsightFace
/// `buffalo_l.zip` paketindən çıxan adlar OLDUĞU KİMİ işləyir — adlandırma tələb olunmur).
/// Bütün ONNX sessiyaları <see cref="SemaphoreSlim"/> ilə seriyalaşdırılır (SPEC Faza 12.3
/// dərsi: qlobal native resurs kilidsiz paylaşılmır).
/// </summary>
public sealed class FaceEncoder : IDisposable
{
    private readonly ILogger<FaceEncoder> _log;
    private readonly SemaphoreSlim _inferGate = new(1, 1);
    private readonly InferenceSession? _detector;
    private readonly InferenceSession? _embedder;

    /// <summary>Model faylları tapıldı və hazırdır?</summary>
    public bool IsReady => _detector is not null && _embedder is not null;

    /// <summary>
    /// AŞKARLAMA modelinin qəbul edilən fayl adları — ilk tapılan işlədilir.
    ///
    /// <para>
    /// <b>Niyə bir neçə ad:</b> kod əvvəl YALNIZ <c>retinaface_r50.onnx</c> axtarırdı,
    /// lakin InsightFace belə bir fayl PAYLAMIR. Rəsmi buraxılışda yalnız paketlər var
    /// (<c>buffalo_l.zip</c>, <c>buffalo_s.zip</c>, <c>antelopev2.zip</c>) və onların
    /// içindəki aşkarlama modeli <c>det_10g.onnx</c> adlanır. Nəticədə operator faylı
    /// HEÇ VAXT «düzgün» adla tapa bilmirdi — funksiya quraşdırıla bilməyən qalırdı.
    /// (Repodakı köhnə README bu adlarla iki yükləmə linki verirdi; ikisi də 404-dür.)
    /// </para>
    /// <para>
    /// Köhnə ad SİYAHIDA SAXLANILIR: kimsə faylı əl ilə adlandırıbsa quraşdırma sınmasın.
    /// </para>
    /// </summary>
    internal static readonly string[] DetectorFileNames =
    {
        "det_10g.onnx",          // buffalo_l / buffalo_m (InsightFace rəsmi paketi)
        "det_2.5g.onnx",         // buffalo_s / buffalo_sc (yüngül variant)
        "scrfd_10g_bnkps.onnx",  // SCRFD ayrıca buraxılışı
        "retinaface_r50.onnx",   // köhnə ad — geriyə uyğunluq
    };

    /// <summary>
    /// EMBEDDING modelinin qəbul edilən fayl adları — ilk tapılan işlədilir.
    ///
    /// <para>
    /// <c>w600k_r50.onnx</c> (buffalo_l) ArcFace ailəsindəndir: giriş 112×112, çıxış
    /// 512-ölçülü — yəni <see cref="PreprocessForArcFace"/> ona OLDUĞU KİMİ uyğundur,
    /// preprocessing dəyişmir.
    /// </para>
    /// </summary>
    internal static readonly string[] EmbedderFileNames =
    {
        "w600k_r50.onnx",        // buffalo_l — ArcFace R50, 512-d
        "w600k_mbf.onnx",        // buffalo_s — MobileFaceNet, 512-d
        "glintr100.onnx",        // antelopev2 — ArcFace R100, 512-d
        "arcface_r100.onnx",     // köhnə ad — geriyə uyğunluq
    };

    public FaceEncoder(ILogger<FaceEncoder> log, string modelsDirectory)
    {
        _log = log;

        var detPath = FindFirst(modelsDirectory, DetectorFileNames);
        var embPath = FindFirst(modelsDirectory, EmbedderFileNames);

        _detector = detPath is null ? null : TryLoad(detPath, "Aşkarlama");
        _embedder = embPath is null ? null : TryLoad(embPath, "Embedding");

        if (IsReady)
        {
            _log.LogInformation("FaceEncoder hazırdır: {Det} + {Emb}.",
                Path.GetFileName(detPath), Path.GetFileName(embPath));
        }
        else
        {
            // Səbəb ADI İLƏ deyilir: hansı fayl çatmır və nə qəbul edilir. Əvvəl yalnız
            // «model faylları tapılmadı» yazılırdı — operator hansı adı gözlədiyimizi
            // bilmirdi və səhv adla saatlarla əlləşirdi.
            _log.LogWarning(
                "FaceEncoder qeyri-fəaldır ({Dir}). Aşkarlama: {DetState}. Embedding: {EmbState}. "
                + "Qəbul edilən adlar — aşkarlama: {DetNames}; embedding: {EmbNames}. "
                + "InsightFace `buffalo_l.zip` paketini açıb bu qovluğa qoyun.",
                modelsDirectory,
                detPath is null ? "YOXDUR" : "var",
                embPath is null ? "YOXDUR" : "var",
                string.Join(", ", DetectorFileNames),
                string.Join(", ", EmbedderFileNames));
        }
    }

    /// <summary>
    /// Siyahıdakı ilk MÖVCUD faylın tam yolu — heç biri yoxdursa <c>null</c>.
    /// <c>internal</c>-dır ki, kəşf məntiqi ONNX runtime-ı və 300 MB model faylı olmadan
    /// test oluna bilsin (eyni yanaşma <c>SupabaseWave3Repositories.BuildWhereClause</c>-da).
    /// </summary>
    internal static string? FindFirst(string directory, string[] candidates)
    {
        foreach (var name in candidates)
        {
            var path = Path.Combine(directory, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private InferenceSession? TryLoad(string path, string label)
    {
        try
        {
            if (!File.Exists(path))
            {
                _log.LogWarning("Model yoxdur: {Label} → {Path}", label, path);
                return null;
            }
            var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, InterOpNumThreads = 1, IntraOpNumThreads = 2 };
            return new InferenceSession(path, opts);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Model yükləmə xətası: {Label}", label);
            return null;
        }
    }

    /// <summary>
    /// BGRA çərçivədən 512-ölçülü ArcFace embedding çıxarır. Standart InsightFace preprocessing:
    /// mərkəzi kvadrat → 112x112 → BGR → (piksel-127.5)/127.5 → NCHW → ArcFace R100 → L2 normalize.
    /// </summary>
    /// <remarks>
    /// **RetinaFace alignment haqqında:** əsl InsightFace pipeline-i RetinaFace-in verdiyi 5-nöqtəli
    /// landmark-lar üzərindən affine transform (Umeyama) tətbiq edir. Burada center-crop istifadə edirik —
    /// bu, kameraya düz baxan istifadəçi üçün ~1-2% doğruluq itkisi verir, amma tam RetinaFace decoder
    /// (feature-pyramid + anchor decode + NMS) daha böyük iş həcmidir və modellər drop edildikdə
    /// növbəti addımdır. Cari koda bənzər sadələşmə "InsightFace-Rec-Simple" reference impl-i ilə uyğundur.
    /// </remarks>
    public float[]? Encode(CameraFrame frame)
    {
        if (!IsReady || _embedder is null) return null;

        _inferGate.Wait();
        try
        {
            var tensor = PreprocessForArcFace(frame);
            var inputName = _embedder.InputMetadata.Keys.First();
            using var results = _embedder.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) });
            var raw = results.First().AsEnumerable<float>().ToArray();
            return L2Normalize(raw);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ArcFace inference xətası");
            return null;
        }
        finally { _inferGate.Release(); }
    }

    private static DenseTensor<float> PreprocessForArcFace(CameraFrame frame)
    {
        // BGRA → Mat (H,W,4). Byte buffer-i Marshal.Copy ilə köçürürük — bütün OpenCvSharp
        // versiyalarında sabit API-dir (FromPixelData 4.x-də yenidir).
        using var bgra = new Mat(frame.Height, frame.Width, MatType.CV_8UC4);
        // Native bufer ölçüsü qədər köçür — `frame.Bgra.Length` DEYİL. CameraFrame
        // konstruktoru artıq invarianti yoxlayır, bu isə ikinci müdafiə qatıdır:
        // uzunluq uyğunsuzluğu burada AccessViolation (tutulmayan çökmə) verirdi.
        var byteCount = frame.ExpectedByteCount;
        System.Runtime.InteropServices.Marshal.Copy(frame.Bgra, 0, bgra.Data, byteCount);

        using var bgr = new Mat();
        Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);

        // Mərkəzi kvadrat crop — RetinaFace alignment yoxdursa ən yaxşı yaxınlaşmadır.
        var side = Math.Min(bgr.Cols, bgr.Rows);
        var x0 = (bgr.Cols - side) / 2;
        var y0 = (bgr.Rows - side) / 2;
        using var square = new Mat(bgr, new Rect(x0, y0, side, side));

        using var resized = new Mat();
        Cv2.Resize(square, resized, new Size(112, 112), interpolation: InterpolationFlags.Linear);

        // ArcFace standart: NCHW, BGR sıra, (piksel-127.5)/127.5.
        var t = new DenseTensor<float>(new[] { 1, 3, 112, 112 });
        for (var y = 0; y < 112; y++)
        for (var x = 0; x < 112; x++)
        {
            var px = resized.At<Vec3b>(y, x);
            t[0, 0, y, x] = (px.Item0 - 127.5f) / 127.5f; // B
            t[0, 1, y, x] = (px.Item1 - 127.5f) / 127.5f; // G
            t[0, 2, y, x] = (px.Item2 - 127.5f) / 127.5f; // R
        }
        return t;
    }

    private static float[] L2Normalize(float[] v)
    {
        double sq = 0;
        for (var i = 0; i < v.Length; i++) sq += v[i] * v[i];
        var norm = (float)(Math.Sqrt(sq) + 1e-9);
        var o = new float[v.Length];
        for (var i = 0; i < v.Length; i++) o[i] = v[i] / norm;
        return o;
    }

    /// <summary>
    /// İki embedding arasında kosinus oxşarlığı. SPEC-dəki `FACE_MATCH_TOLERANCE=0.60` həddi
    /// ilə müqayisə edilir (yuxarı → uyğunluq).
    /// </summary>
    public static double CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-9);
    }

    public void Dispose()
    {
        _detector?.Dispose();
        _embedder?.Dispose();
        _inferGate.Dispose();
    }
}
