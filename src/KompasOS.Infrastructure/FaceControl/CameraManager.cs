using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Devices;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 12.1 — Native <see cref="VideoCapture"/> obyekti YALNIZ TƏK dedicated
/// <see cref="Task"/>-a bağlıdır. Bütün oxu sorğuları <see cref="Channel{T}"/> vasitəsilə
/// göndərilir; kilid tələb etmir. Python versiyasında kamera use-after-free bug-ının
/// C# ekvivalent həllidir.
/// </summary>
/// <remarks>
/// **NIYƏ DEDICATED THREAD:** OpenCvSharp-in <c>VideoCapture</c>-i native V4L2/DirectShow
/// resursu tutur — çoxlu thread-dən Read/Release çağrılışı native səviyyədə race yaradır.
/// Python versiyasında bir sap açır, digəri bağlayır → use-after-free və app çökür.
/// TƏK sap resursu təməldən idarə edir; başqa sap ancaq <c>Channel</c>-ə sorğu qoyur.
/// </remarks>
public sealed class CameraManager : IAsyncDisposable
{
    private readonly ILogger<CameraManager> _log;
    private readonly int _cameraIndex;

    private readonly Channel<CameraRequest> _requests = Channel.CreateUnbounded<CameraRequest>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _worker;

    public CameraManager(ILogger<CameraManager> log, int cameraIndex = 0)
    {
        _log = log;
        _cameraIndex = cameraIndex;
        _worker = Task.Run(() => RunAsync(_shutdownCts.Token));
    }

    /// <summary>
    /// SPEC — istifadəçi kamera picker-də seçim yadda saxlayıbsa həmin indeksi götürür;
    /// yoxdursa <c>0</c> (default webcam). Selection store xətası kritik deyil — <c>0</c>-a düşür,
    /// çünki daxili webcam demək olar ki, həmişə <c>0</c> indeksdədir.
    /// </summary>
    /// <remarks>
    /// Konstruktor sinxrondur; store-un <c>Task</c>-i <c>.GetAwaiter().GetResult()</c> ilə gözlənilir —
    /// disk oxusu millisekundlarla ölçülür, deadlock riski yoxdur (WPF sync context DI provider-də
    /// aktiv deyil, host çağırışı background thread-də olur).
    /// </remarks>
    public CameraManager(ILogger<CameraManager> log, ICameraSelectionStore selectionStore)
        : this(log, ReadIndex(log, selectionStore))
    {
    }

    private static int ReadIndex(ILogger<CameraManager> log, ICameraSelectionStore store)
    {
        try
        {
            return store.GetSelectedIndexAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Kamera seçimi oxunmadı, default 0-a düşür.");
            return 0;
        }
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
        VideoCapture? cap = null;
        _log.LogInformation("CameraManager dedicated thread başladı (thread id {Tid}).", Environment.CurrentManagedThreadId);
        try
        {
            await foreach (var req in _requests.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    switch (req.Op)
                    {
                        case CameraOp.Capture:
                            var frame = TryCapture(ref cap);
                            req.Completion.TrySetResult(frame);
                            break;
                    }
                }
                catch (OperationCanceledException) { req.Completion.TrySetCanceled(); }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Kamera sorğusu xətası");
                    req.Completion.TrySetException(ex);
                }
            }
        }
        finally
        {
            // Resursun tək yerdə açıldığı və tək yerdə bağlandığı zəmanət.
            cap?.Dispose();
            _log.LogInformation("CameraManager thread dayandı.");
        }
    }

    private CameraFrame? TryCapture(ref VideoCapture? cap)
    {
        // Lazy open: kamera yalnız birinci sorğuda açılır. Açıla bilmirsə null qaytarır
        // və növbəti sorğuda yenidən cəhd edir (headless CI mühitində normal davranış).
        if (cap is null)
        {
            try
            {
                var v = new VideoCapture(_cameraIndex);
                if (!v.IsOpened())
                {
                    v.Dispose();
                    _log.LogWarning("VideoCapture({Index}) açılmadı — kamera yoxdur və ya artıq istifadədədir.", _cameraIndex);
                    return null;
                }
                cap = v;
                _log.LogInformation("VideoCapture({Index}) açıldı: {W}x{H}.", _cameraIndex, cap.FrameWidth, cap.FrameHeight);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "VideoCapture yaratmaq mümkün olmadı.");
                return null;
            }
        }

        using var mat = new Mat();
        if (!cap.Read(mat) || mat.Empty()) return null;

        // Mat BGR-dir; BGRA-ya çeviririk ki, WPF `WriteableBitmap` (Bgra32) birbaşa götürsün.
        using var bgra = new Mat();
        Cv2.CvtColor(mat, bgra, ColorConversionCodes.BGR2BGRA);
        var buffer = new byte[bgra.Rows * bgra.Cols * 4];
        System.Runtime.InteropServices.Marshal.Copy(bgra.Data, buffer, 0, buffer.Length);
        return new CameraFrame(bgra.Cols, bgra.Rows, buffer);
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
