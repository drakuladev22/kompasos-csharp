using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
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

    /// <summary>
    /// Köhnə (scope-suz) yol — FAZA 6 / Y-10-dan sonra ROOT scope ilə işləyir.
    /// <para>
    /// Root scope RLS filtrini ATIR, yəni bu yol bütün kirayəçilərin sətrini görə bilər.
    /// Ona görə port səviyyəsində <c>[Obsolete]</c>-dir: yeni çağırışlar scope-lu
    /// overload-a keçməlidir.
    /// </para>
    /// </summary>
    public Task<FaceGateResult> VerifyAsync(Guid userId, FaceGatePoint point, CancellationToken cancellationToken = default)
        => _verification.VerifyAsync(TenantScope.Root, userId, point, cancellationToken);

    public Task<FaceGateResult> VerifyAsync(
        TenantScope scope, Guid userId, FaceGatePoint point, CancellationToken cancellationToken = default)
        => _verification.VerifyAsync(scope, userId, point, cancellationToken);
}
