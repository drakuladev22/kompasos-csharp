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

    public bool IsReady => _model is not null;

    public AntiSpoofingService(ILogger<AntiSpoofingService> log, string modelsDirectory)
    {
        _log = log;
        var path = Path.Combine(modelsDirectory, "anti_spoofing_v2.onnx");
        try
        {
            if (!File.Exists(path))
            {
                _log.LogWarning("AntiSpoofing modeli yoxdur: {Path}", path);
                return;
            }
            _model = new InferenceSession(path);
            _log.LogInformation("AntiSpoofing hazırdır: MiniFASNet yükləndi.");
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

    private static DenseTensor<float> PreprocessForMiniFasNet(CameraFrame frame)
    {
        using var bgra = new Mat(frame.Height, frame.Width, MatType.CV_8UC4);
        System.Runtime.InteropServices.Marshal.Copy(frame.Bgra, 0, bgra.Data, frame.Bgra.Length);
        using var bgr = new Mat();
        Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);

        var side = Math.Min(bgr.Cols, bgr.Rows);
        var x0 = (bgr.Cols - side) / 2;
        var y0 = (bgr.Rows - side) / 2;
        using var square = new Mat(bgr, new Rect(x0, y0, side, side));

        using var resized = new Mat();
        Cv2.Resize(square, resized, new Size(80, 80), interpolation: InterpolationFlags.Linear);

        // MiniFASNet: NCHW, BGR, piksel/255.0.
        var t = new DenseTensor<float>(new[] { 1, 3, 80, 80 });
        for (var y = 0; y < 80; y++)
        for (var x = 0; x < 80; x++)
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
        // Silent-Face-Anti-Spoofing çıxışı adətən [fake, real]; softmax tətbiq et.
        if (logits.Length < 2) return 0.0;
        double max = logits[0], other = logits[1];
        if (other > max) max = other;
        var e0 = Math.Exp(logits[0] - max);
        var e1 = Math.Exp(logits[1] - max);
        var sum = e0 + e1;
        return e1 / (sum + 1e-9); // real sinif indeksi 1
    }

    /// <summary>
    /// Çoxlu-kadr birləşməsi (SPEC bənd 12 — "photo attack"-a qarşı). Ən azı 3 kadrın orta balı
    /// <see cref="Core.Domain.Auth.FaceControlPolicy.MinLivenessScore"/>-dan yüksək olmalıdır.
    /// </summary>
    public double ScoreSequence(System.Collections.Generic.IReadOnlyList<CameraFrame> frames)
    {
        if (frames.Count == 0 || !IsReady) return 0.0;
        double sum = 0;
        foreach (var f in frames) sum += ScoreFrame(f);
        return sum / frames.Count;
    }

    public void Dispose()
    {
        _model?.Dispose();
        _gate.Dispose();
    }
}
