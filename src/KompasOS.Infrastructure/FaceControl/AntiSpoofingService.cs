using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;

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

    /// <summary>Tək bir kadrda liveness balı (0..1). Real impl model çıxışını normalizə edir.</summary>
    public double ScoreFrame(CameraFrame frame)
    {
        if (!IsReady) return 0.0;
        _gate.Wait();
        try
        {
            // Real impl: 80x80 crop → MiniFASNet → softmax → real/fake balı.
            // Placeholder: 0.0 qaytarır. Model qoyulduqda tam impl əlavə olunur.
            return 0.0;
        }
        finally { _gate.Release(); }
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
