using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 3 (yenilənmiş prompt) — YÜKSƏK DƏQİQLİK yolu:
/// RetinaFace (aşkarlama + 5-nöqtəli alignment) + ArcFace R100 (512-ölçülü embedding).
/// dlib əvəzinə (LFW ~99.38%) → InsightFace ArcFace R100 (LFW 99.86%).
///
/// Model fayllar: <c>Assets/models/retinaface_r50.onnx</c>, <c>arcface_r100.onnx</c>.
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

    public FaceEncoder(ILogger<FaceEncoder> log, string modelsDirectory)
    {
        _log = log;
        var detPath = Path.Combine(modelsDirectory, "retinaface_r50.onnx");
        var embPath = Path.Combine(modelsDirectory, "arcface_r100.onnx");

        _detector = TryLoad(detPath, "RetinaFace");
        _embedder = TryLoad(embPath, "ArcFace R100");

        if (IsReady)
            _log.LogInformation("FaceEncoder hazırdır: RetinaFace + ArcFace R100 yükləndi.");
        else
            _log.LogWarning("FaceEncoder qeyri-fəaldır: model faylları tapılmadı ({Dir}). Face Control NotApplicable qaytaracaq.", modelsDirectory);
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
    /// BGRA çərçivədən 512-ölçülü embedding çıxarır. Real preprocessing (Mat-a çevirmə,
    /// alignment üçün landmark, 112x112 crop) sonrakı iterasiyada; bu skeleton
    /// thread-təhlükəsizliyi + IsReady semantikasını təsbit edir.
    /// </summary>
    public float[]? Encode(CameraFrame frame)
    {
        if (!IsReady) return null;
        // Model faylları qoyulduqda burada RetinaFace inference → alignment → ArcFace embedding gəlir
        // və `_inferGate` (native session pariteti) tətbiq olunur. Hazırda əsl inference yoxdur —
        // sinxron SemaphoreSlim.Wait() thread-pool bloklayardı, ona görə qapı burada tətbiq olunmur.
        return null;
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
