using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// FAZA 6 / Y-10 — <see cref="IFaceCaptureService"/>-in ONNX adapteri.
///
/// <para>
/// Mövcud <see cref="FaceEnrollmentService"/>-i (5-kadr ortalama, liveness, keyfiyyət
/// süzgəci) Core portuna bağlayır. Həmin servis TAM yazılmışdı və DI-ə qeyd edilmişdi,
/// lakin ONU ÇAĞIRAN yox idi — bu adapter həmin körpüdür.
/// </para>
///
/// <para>
/// <b>Nəticə kodları itirilmir:</b> hər <c>EnrollmentOutcome</c> ayrıca səbəb mətninə
/// çevrilir. Tək «alınmadı» mesajı operatoru kameranı yoxlamağa göndərərdi, halbuki
/// problem işıqlandırma (liveness) və ya modelin yüklənməməsi ola bilər.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class OnnxFaceCaptureService : IFaceCaptureService
{
    private readonly FaceEnrollmentService _enrollment;
    private readonly FaceEncoder _encoder;

    public OnnxFaceCaptureService(FaceEnrollmentService enrollment, FaceEncoder encoder)
    {
        _enrollment = enrollment ?? throw new ArgumentNullException(nameof(enrollment));
        _encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
    }

    public bool IsReady => _encoder.IsReady;

    public async Task<FaceCaptureResult> CaptureEnrollmentAsync(
        Guid employeeId, CancellationToken ct = default)
    {
        var result = await _enrollment.EnrollAsync(employeeId, ct).ConfigureAwait(false);

        if (result.Outcome == EnrollmentOutcome.Success && result.MeanEmbedding is not null)
        {
            // Kadr XAM ötürülür (BGRA8) — kodlaşdırma təqdimat qatının işidir.
            var snapshot = result.Representative is { } frame
                ? new FaceSnapshot(frame.Width, frame.Height, frame.Bgra)
                : null;
            return new FaceCaptureResult(
                result.MeanEmbedding, LivenessScore: result.LivenessScore, Snapshot: snapshot);
        }

        var (code, message) = result.Outcome switch
        {
            EnrollmentOutcome.ModelsUnavailable => ("models_unavailable",
                "Üz tanıma modelləri yüklənməyib — Assets/models qovluğunu yoxlayın."),
            EnrollmentOutcome.CameraTimeout => ("camera_timeout",
                "Kameradan kadr alınmadı — kameranın qoşulduğunu və başqa proqram tərəfindən tutulmadığını yoxlayın."),
            EnrollmentOutcome.LivenessFailed => ("liveness_failed",
                "Canlılıq yoxlaması keçmədi — işıqlandırmanı artırın və ekran/foto deyil, canlı üz göstərin."),
            EnrollmentOutcome.NoFaceDetected => ("no_face",
                "Kadrlarda üz aşkarlanmadı — kameraya düz baxın və çərçivəyə tam sığın."),
            _ => ("unknown", "Üz qeydiyyatı alınmadı."),
        };

        return new FaceCaptureResult(null, code, message, result.LivenessScore);
    }
}
