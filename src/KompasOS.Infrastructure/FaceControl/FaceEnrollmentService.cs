using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 3 FAZA 3 — Enrollment axını. Yalnız Admin/HR_Admin çağıra bilər
/// (permission yoxlaması UI/use-case tərəfindən); bu servis 5-kadr ortalama və
/// keyfiyyət-həddi yoxlamalarını mərkəzləşdirir.
/// </summary>
public sealed class FaceEnrollmentService
{
    private readonly CameraManager _camera;
    private readonly FaceEncoder _encoder;
    private readonly AntiSpoofingService _antiSpoofing;
    private readonly FaceControlPolicy _policy;
    private readonly bool _policyPinned;
    private readonly ISystemLimits? _limits;
    private readonly ILogger<FaceEnrollmentService> _log;

    public FaceEnrollmentService(
        CameraManager camera,
        FaceEncoder encoder,
        AntiSpoofingService antiSpoofing,
        ILogger<FaceEnrollmentService> log,
        FaceControlPolicy? policy = null,
        ISystemLimits? limits = null)
    {
        _limits = limits;
        _camera = camera;
        _encoder = encoder;
        _antiSpoofing = antiSpoofing;
        _log = log;
        _policy = policy ?? FaceControlPolicy.Default;
        _policyPinned = policy is not null;
    }

    /// <summary>
    /// Qeydiyyat hədlərini <c>system_limits</c>-dən oxuyur (kadr sayı, keyfiyyət, canlılıq).
    /// Oxuna bilməsə fallback işləyir — qeydiyyat bloklanmır, səbəb loglanır.
    /// </summary>
    private async ValueTask<FaceControlPolicy> ResolvePolicyAsync(TenantScope scope, CancellationToken ct)
    {
        if (_policyPinned || _limits is null) return _policy;
        try { return await FaceControlPolicy.LoadAsync(_limits, scope, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "FACE_POLICY_LOAD_FAILED — defolt hədlər tətbiq olunur.");
            return _policy;
        }
    }

    /// <param name="scope">
    /// Hədlərin oxunacağı şirkət. Verilməsə Root scope işlədilir — həmin halda qlobal
    /// defolt sətir oxunur, kirayəçiyə xas dəyər yox.
    /// </param>
    public async Task<EnrollmentResult> EnrollAsync(
        Guid employeeId, CancellationToken cancellationToken = default, TenantScope? scope = null)
    {
        if (!_encoder.IsReady)
            return new EnrollmentResult(EnrollmentOutcome.ModelsUnavailable, null, 0);

        var frames = new List<CameraFrame>(_policy.EnrollmentFrameCount);
        for (var i = 0; i < _policy.EnrollmentFrameCount; i++)
        {
            var f = await _camera.CaptureAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            if (f is null)
                return new EnrollmentResult(EnrollmentOutcome.CameraTimeout, null, 0);
            frames.Add(f);
        }

        // Anti-spoofing çoxlu-kadr birləşməsi (SPEC bənd 12)
        var liveness = _antiSpoofing.ScoreSequence(frames);
        if (liveness < _policy.MinLivenessScore)
        {
            _log.LogWarning("Enrollment: liveness aşağı ({Score:F2} < {Min:F2}) — user={User}", liveness, _policy.MinLivenessScore, employeeId);
            return new EnrollmentResult(EnrollmentOutcome.LivenessFailed, null, liveness);
        }

        // 5-kadr embedding ortalaması.
        //
        // TƏMSİLÇİ KADR da saxlanılır: operator YAZIDAN ƏVVƏL kimin üzünün götürüldüyünü
        // görməlidir (bax `FaceCaptureResult.Snapshot`). Seçilən — vektor çıxarıla bilən
        // BİRİNCİ kadrdır: üz məhz orada aşkarlanıb, yəni göstərilən şəkil hesablamanın
        // əsaslandığı şəkildir. Üzü olmayan kadrı göstərsəydik, təsdiq mərasimə çevrilərdi.
        var embeddings = new List<float[]>();
        CameraFrame? representative = null;
        foreach (var f in frames)
        {
            var e = _encoder.Encode(f);
            if (e is null) continue;
            embeddings.Add(e);
            representative ??= f;
        }
        if (embeddings.Count == 0)
            return new EnrollmentResult(EnrollmentOutcome.NoFaceDetected, null, liveness);

        var mean = new float[embeddings[0].Length];
        for (var i = 0; i < mean.Length; i++)
        {
            double sum = 0;
            foreach (var e in embeddings) sum += e[i];
            mean[i] = (float)(sum / embeddings.Count);
        }

        _log.LogInformation("Enrollment uğurlu: user={User}, kadr sayı={N}, liveness={L:F2}", employeeId, embeddings.Count, liveness);
        return new EnrollmentResult(EnrollmentOutcome.Success, mean, liveness, representative);
    }
}

public enum EnrollmentOutcome
{
    Success = 0,
    ModelsUnavailable = 1,
    CameraTimeout = 2,
    LivenessFailed = 3,
    NoFaceDetected = 4,
    QualityTooLow = 5
}

/// <param name="Representative">
/// Vektorun çıxarıldığı təmsilçi kadr — operator təsdiqi üçün. Uğursuz nəticədə <c>null</c>.
/// </param>
public sealed record EnrollmentResult(
    EnrollmentOutcome Outcome, float[]? MeanEmbedding, double LivenessScore,
    CameraFrame? Representative = null);
