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
    /// <remarks>
    /// Timeout və ya manager shutdown baş verərsə <c>null</c> qaytarır (kadr yoxdur semantikası).
    /// YALNIZ çağıranın öz <paramref name="cancellationToken"/>-i işə düşərsə
    /// <see cref="OperationCanceledException"/> throw olunur.
    /// </remarks>
    public async Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<CameraFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token, _shutdownCts.Token);
        using var registration = linked.Token.Register(() =>
        {
            if (cancellationToken.IsCancellationRequested)
                completion.TrySetCanceled(cancellationToken);
            else
                completion.TrySetResult(null);
        });
        try
        {
            await _requests.Writer.WriteAsync(new CameraRequest(CameraOp.Capture, completion), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        return await completion.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Son sorğudan bu qədər sonra kamera BURAXILIR (növbəti sorğu yenidən açır).
    ///
    /// <para>
    /// <b>Niyə (canlı QA, 2026-09-28):</b> kamera girişdəki üz yoxlamasında açılırdı və proses
    /// bağlanana qədər TUTULURDU. Nəticə: bütün iş günü kamera işığı yanırdı, başqa proqram
    /// (video zəng) kameranı ala bilmirdi, eyni kompüterdə ikinci KompasOS pəncərəsinin üz
    /// yoxlaması isə bir kadr belə almayıb rədd olunurdu. Üz yoxlaması saniyələr içində bir
    /// neçə kadr istəyir, önizləmə ekranları isə yarım saniyədən bir — 30 saniyəlik boşluq
    /// onların heç birini yenidən açılışa məcbur etmir. Kamera sap modelinin hissəsidir
    /// (CLAUDE.md §5, CameraManager sətri), Root parametri deyil.
    /// </para>
    /// </summary>
    internal static readonly TimeSpan IdleRelease = TimeSpan.FromSeconds(30);

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        VideoCapture? cap = null;
        _log.LogInformation("CameraManager dedicated thread başladı (thread id {Tid}).", Environment.CurrentManagedThreadId);
        try
        {
            while (true)
            {
                if (cap is null)
                {
                    if (!await _requests.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) break;
                }
                else
                {
                    // Kamera açıqdır: növbəti sorğunu YALNIZ boşluq həddi qədər gözlə. Buraxma da
                    // açılış kimi BU sapda olur — resursun tək sahibi qaydası pozulmur.
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    idle.CancelAfter(IdleRelease);
                    try
                    {
                        if (!await _requests.Reader.WaitToReadAsync(idle.Token).ConfigureAwait(false)) break;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        cap.Dispose();
                        cap = null;
                        _log.LogInformation("VideoCapture({Index}) boşda buraxıldı ({Seconds} s sorğu yoxdur).",
                            _cameraIndex, IdleRelease.TotalSeconds);
                        continue;
                    }
                }

                while (_requests.Reader.TryRead(out var req))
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
        }
        finally
        {
            // Resursun tək yerdə açıldığı və tək yerdə bağlandığı zəmanət.
            cap?.Dispose();
            _log.LogInformation("CameraManager thread dayandı.");
        }
    }

    // Kamera aça bilmədikdən sonra hər sorğuda yenidən enumerate etmək DirectShow-da 100+ms sürür.
    // Backoff: uğursuzluqdan sonra 2 saniyə ərzində yenidən cəhd etmə — sıraya yığılmış istəklərə
    // dərhal null qaytar (test ssenarilərində 20 paralel istəyin timeout-a düşməməsi üçün kritik).
    private DateTime _nextOpenAttemptUtc = DateTime.MinValue;
    private static readonly TimeSpan OpenFailBackoff = TimeSpan.FromSeconds(2);

    private CameraFrame? TryCapture(ref VideoCapture? cap)
    {
        if (cap is null)
        {
            if (DateTime.UtcNow < _nextOpenAttemptUtc) return null;
            try
            {
                var v = new VideoCapture(_cameraIndex);
                if (!v.IsOpened())
                {
                    v.Dispose();
                    _nextOpenAttemptUtc = DateTime.UtcNow + OpenFailBackoff;
                    _log.LogWarning("VideoCapture({Index}) açılmadı — kamera yoxdur və ya artıq istifadədədir.", _cameraIndex);
                    return null;
                }
                cap = v;
                _log.LogInformation("VideoCapture({Index}) açıldı: {W}x{H}.", _cameraIndex, cap.FrameWidth, cap.FrameHeight);
            }
            catch (Exception ex)
            {
                _nextOpenAttemptUtc = DateTime.UtcNow + OpenFailBackoff;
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

/// <summary>
/// Bir kamera kadrı — BGRA8 (4 bayt/piksel).
/// <para>
/// <b>KRİTİK invariant (CLAUDE.md concurrency/crash sinfi):</b> <see cref="Bgra"/>-nın
/// uzunluğu DƏQİQ <c>Width * Height * 4</c> olmalıdır. Preprocess kodu bu buferi
/// <c>Marshal.Copy(...)</c> ilə <c>Width×Height×CV_8UC4</c> ölçüsündə ayrılmış NATIVE
/// OpenCV buferinə köçürür. Uzunluq böyük olarsa native heap-dən kənara yazılır →
/// <c>AccessViolationException</c> (tutulmayan, prosesi dərhal öldürür). Bu, məhz
/// Python versiyasında müşahidə olunan izahsız çökmə sinfidir — invariant burada,
/// tək nöqtədə məcburi edilir.
/// </para>
/// </summary>
public sealed record CameraFrame
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Bgra { get; }

    /// <summary>BGRA8 üçün gözlənilən bayt sayı.</summary>
    public int ExpectedByteCount => checked(Width * Height * 4);

    public CameraFrame(int width, int height, byte[] bgra)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), width, "Width müsbət olmalıdır.");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), height, "Height müsbət olmalıdır.");
        ArgumentNullException.ThrowIfNull(bgra);

        var expected = checked(width * height * 4);
        if (bgra.Length != expected)
            throw new ArgumentException(
                $"BGRA buferinin uzunluğu {bgra.Length}, gözlənilən {expected} ({width}x{height}x4). " +
                "Uyğunsuzluq native heap pozuntusuna və prosesin çökməsinə səbəb olur.",
                nameof(bgra));

        Width = width;
        Height = height;
        Bgra = bgra;
    }
}
