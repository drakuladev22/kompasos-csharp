using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 12.1 — Native VideoCapture obyekti YALNIZ TƏK dedicated <see cref="Task"/>-a bağlıdır.
/// Bütün oxu sorğuları <see cref="Channel{T}"/> vasitəsilə göndərilir; kilid tələb etmir.
/// Python versiyasında kamera use-after-free bug-ının C# ekvivalent həllidir.
/// </summary>
/// <remarks>
/// Real <c>OpenCvSharp4</c> inteqrasiyası CSHARP-3 FAZA 2 sonrakı iterasiyalarında əlavə olunacaq;
/// bu sinif thread modelini indi qurur ki, sonrakı impl köhnə interfeysi qırmasın.
/// </remarks>
public sealed class CameraManager : IAsyncDisposable
{
    private readonly ILogger<CameraManager> _log;
    // Unbounded queue: sorğular ardıcıl icra üçün dedicated thread-ə düzülür.
    // Hər sorğunun öz cancellation-i vardır — timeout individual thread-də deyil, çağırıcıda.
    private readonly Channel<CameraRequest> _requests = Channel.CreateUnbounded<CameraRequest>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _worker;

    public CameraManager(ILogger<CameraManager> log)
    {
        _log = log;
        _worker = Task.Run(() => RunAsync(_shutdownCts.Token));
    }

    /// <summary>Bir kadr istəyi göndər — dedicated thread tərəfindən icra olunur.</summary>
    public async Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<CameraFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token, _shutdownCts.Token);
        linked.Token.Register(() => completion.TrySetCanceled(linked.Token));
        await _requests.Writer.WriteAsync(new CameraRequest(CameraOp.Capture, completion), linked.Token).ConfigureAwait(false);
        return await completion.Task.ConfigureAwait(false);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        // BURADA VideoCapture obyekti YARADILIR — YALNIZ BU SAP OXUYUR.
        // Real impl: `using var cap = new VideoCapture(0);`
        _log.LogInformation("CameraManager dedicated thread başladı (thread id {Tid}).", Environment.CurrentManagedThreadId);
        await foreach (var req in _requests.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                switch (req.Op)
                {
                    case CameraOp.Capture:
                        // CSHARP-3 sonrakı iterasiyada: cap.Read(frame); Mat → BGRA konvertasiya
                        req.Completion.TrySetResult(null); // placeholder
                        break;
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Kamera sorğusu xətası");
                req.Completion.TrySetException(ex);
            }
        }
        _log.LogInformation("CameraManager thread dayandı.");
    }

    public async ValueTask DisposeAsync()
    {
        _requests.Writer.TryComplete();
        _shutdownCts.Cancel();
        try { await _worker.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _shutdownCts.Dispose();
    }
}

internal enum CameraOp { Capture }

internal sealed record CameraRequest(CameraOp Op, TaskCompletionSource<CameraFrame?> Completion);

public sealed record CameraFrame(int Width, int Height, byte[] Bgra);
