using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.FaceControl;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Kamera seçimi ekranının qısa-ömürlü önbaxış seansı — <see cref="CameraManager"/>-in
/// ViewModel-in ehtiyac duyduğu iki əməliyyata (kadr oxu + tam söndürmə) daraldılmış üzü.
/// <para>
/// <b>Niyə ayrıca tip:</b> önbaxışın söndürülməsi UI thread-i BLOKLAMAMALIDIR (K-09 —
/// determinist deadlock). Bu invariantı yalnız real kamera ilə yoxlamaq mümkün deyildi;
/// seam sayəsində söndürmə axını saxta seansla, kamera olmadan test olunur.
/// </para>
/// </summary>
public interface ICameraPreviewSession : IAsyncDisposable
{
    /// <summary>Bir kadr istəyir; kadr yoxdursa <c>null</c>.</summary>
    Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>
/// Prod realizasiyası — hər seans üçün AYRI <see cref="CameraManager"/> (native handle
/// sızmasın deyə seans bitəndə tam <c>DisposeAsync</c> olunur).
/// </summary>
internal sealed class CameraManagerPreviewSession : ICameraPreviewSession
{
    private readonly CameraManager _manager;

    public CameraManagerPreviewSession(ILoggerFactory loggerFactory, int cameraIndex)
    {
        _manager = new CameraManager(loggerFactory.CreateLogger<CameraManager>(), cameraIndex);
    }

    public Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
        _manager.CaptureAsync(timeout, cancellationToken);

    public ValueTask DisposeAsync() => _manager.DisposeAsync();
}
