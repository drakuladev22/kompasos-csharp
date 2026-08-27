using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 3 (yenilənmiş prompt) — <see cref="IFaceControlService"/>-in real impl-i.
/// Modellər (RetinaFace + ArcFace + AntiSpoofing) mövcuddursa
/// <see cref="FaceVerificationService"/>-i çağırır; əks halda <see cref="FaceGateOutcome.NotApplicable"/>
/// qaytarır (SPEC Faza 3 FAZA 5 möhtəşəm-deqradasiya tələbi).
/// </summary>
public sealed class OnnxFaceControlService : IFaceControlService
{
    private readonly FaceVerificationService _verification;
    private readonly FaceEncoder _encoder;
    private readonly ILogger<OnnxFaceControlService> _log;

    public OnnxFaceControlService(FaceVerificationService verification, FaceEncoder encoder, ILogger<OnnxFaceControlService> log)
    {
        _verification = verification;
        _encoder = encoder;
        _log = log;
    }

    public bool IsAvailable => _encoder.IsReady;

    public Task<FaceGateResult> VerifyAsync(Guid userId, FaceGatePoint point, CancellationToken cancellationToken = default)
        => _verification.VerifyAsync(userId, point, cancellationToken);
}
