using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// CSHARP-1 baseline stub. Tam kamera + DlibDotNet + 18 anti-fraud bənd CSHARP-3 FAZA 2-də.
/// Kameranın olmadığı test/CI mühitində də möhtəşəm deqradasiya:
/// <see cref="IsAvailable"/> = false, verify → NotApplicable.
/// </summary>
public sealed class FaceControlServiceStub : IFaceControlService
{
    private readonly ILogger<FaceControlServiceStub> _log;
    public FaceControlServiceStub(ILogger<FaceControlServiceStub> log) => _log = log;

    public bool IsAvailable => false;

    public Task<FaceGateResult> VerifyAsync(Guid userId, FaceGatePoint point, CancellationToken cancellationToken = default)
    {
        _log.LogInformation("FaceControl stub çağırıldı: user={User}, point={Point}", userId, point);
        return Task.FromResult(new FaceGateResult(FaceGateOutcome.NotApplicable, 0d, "FaceControl hələ tətbiq olunmayıb (CSHARP-3)."));
    }
}
