using System;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>UI axınının donması aşkarlandı.</summary>
public sealed class UiFreezeEventArgs : EventArgs
{
    public UiFreezeEventArgs(TimeSpan duration, bool recovered)
    {
        Duration = duration;
        Recovered = recovered;
    }

    /// <summary>Donmanın aşkarlanma anına qədərki (və ya bərpaya qədərki) müddəti.</summary>
    public TimeSpan Duration { get; }

    /// <summary><c>true</c> — bu hadisə donmanın BİTDİYİNİ bildirir.</summary>
    public bool Recovered { get; }
}

/// <summary>
/// FAZA 6 / Y-16 — UI axınının donmasını AŞKARLAYAN nəzarətçi.
///
/// <para>
/// <b>Nə sınmışdı:</b> yeganə «performans» ölçəni <c>PerformanceMonitor</c> idi və o,
/// <c>CompositionTarget.Rendering</c>-ə abunədir — YƏNİ UI AXININ ÖZÜNDƏ işləyir. UI
/// donanda render dövrü də dayanır, deməli monitor da susur: məhz ölçmək istədiyimiz
/// hadisə anında alət işləmir. Python versiyasında bu, <c>MainThreadWatchdog</c> +
/// proses supervizoru ilə həll olunmuşdu; C# porta köçürülməmişdi.
/// </para>
///
/// <para>
/// <b>Necə işləyir:</b> nəzarətçi AYRI axında (thread-pool taymeri) işləyir və müntəzəm
/// olaraq UI növbəsinə bir «ping» qoyur. UI axını sağlamdırsa ping icra olunur və
/// «pong» vaxtı yenilənir. UI donubsa ping növbədə QALIR — pong gəlmir və nəzarətçi
/// müddəti ölçə bilir. Bu, donmanı ölçmək üçün yeganə düzgün quruluşdur: ölçən tərəf
/// ölçülən tərəfdən ASILI OLMAMALIDIR.
/// </para>
///
/// <para>
/// <b>Niyə prosesi öldürmür:</b> avtomatik restart açıq işi (yazılmamış forma, açıq
/// modal) itirər. Nəzarətçinin vəzifəsi hadisəni GÖRÜNƏN etməkdir — CRITICAL log +
/// hadisə. Restart qərarı operatorundur; supervizor lazım olsa bu hadisəyə abunə olur.
/// </para>
///
/// <para>
/// <b>Konkurrensiya (Python-da qeyri-sabitliyin mənbəyi olan sahə):</b> <c>async void</c>
/// yoxdur; vəziyyət yalnız <see cref="Interlocked"/>/<c>Volatile</c> ilə oxunub yazılır;
/// taymer geri çağırışı örtüşməyə buraxılmır; <see cref="Dispose"/> idempotentdir.
/// </para>
/// </summary>
public sealed class MainThreadWatchdog : IDisposable
{
    /// <summary>Ping addımı. 2 s — donmanı tez tutmaq üçün kifayət, yük isə praktik olaraq sıfır.</summary>
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Bu müddət ərzində pong gəlməsə UI donmuş sayılır. 5 s — istifadəçinin «proqram
    /// cavab vermir» hiss etdiyi hədddir; daha qısa hədd ağır ekran keçidlərində yalançı
    /// siqnal verərdi.
    /// </summary>
    public static readonly TimeSpan FreezeThreshold = TimeSpan.FromSeconds(5);

    private readonly Action<Action> _postToUiThread;
    private readonly Func<long> _monotonicMs;
    private readonly ILogger<MainThreadWatchdog> _log;

    private Timer? _timer;
    private int _probeGate;          // 0 = boş, 1 = icra olunur
    private int _disposed;
    private long _lastPongMs;
    private int _frozen;             // 0 = sağlam, 1 = donmuş (təkrar hadisə yayılmasın)

    /// <param name="postToUiThread">
    /// UI növbəsinə iş qoyan delegat. Produksiyada
    /// <c>Dispatcher.InvokeAsync(a, DispatcherPriority.Background)</c> —
    /// <b>Background prioriteti qəsdəndir:</b> daha yüksək prioritet ping-i digər işlərin
    /// ÖNÜNƏ keçirər və növbə uzun olsa belə «sağlam» görünərdi.
    /// </param>
    /// <param name="monotonicMs">
    /// Monoton sayğac. Sistem saatını işlətsəydik, saatın dəyişməsi (NTP düzəlişi) yalançı
    /// donma və ya yalançı sağlamlıq verərdi.
    /// </param>
    public MainThreadWatchdog(
        Action<Action> postToUiThread,
        ILogger<MainThreadWatchdog> log,
        Func<long>? monotonicMs = null)
    {
        _postToUiThread = postToUiThread ?? throw new ArgumentNullException(nameof(postToUiThread));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _monotonicMs = monotonicMs ?? (() => Environment.TickCount64);
    }

    /// <summary>Donma aşkarlandı və ya bitdi.</summary>
    public event EventHandler<UiFreezeEventArgs>? FreezeStateChanged;

    /// <summary>Hazırda UI donmuş sayılırmı.</summary>
    public bool IsFrozen => Volatile.Read(ref _frozen) == 1;

    public void Start()
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        Volatile.Write(ref _lastPongMs, _monotonicMs());
        _timer?.Dispose();
        _timer = new Timer(_ => Probe(), null, ProbeInterval, ProbeInterval);
        _log.LogInformation("UI_WATCHDOG_STARTED probe={Probe} threshold={Threshold}",
            ProbeInterval, FreezeThreshold);
    }

    /// <summary>
    /// Bir ölçmə addımı. <c>internal</c>-dır ki, testlər real vaxt gözləmədən addımı
    /// işə sala bilsin.
    /// </summary>
    internal void Probe()
    {
        if (Interlocked.Exchange(ref _probeGate, 1) == 1) return;
        try
        {
            var now = _monotonicMs();
            var silentMs = now - Volatile.Read(ref _lastPongMs);

            if (silentMs >= (long)FreezeThreshold.TotalMilliseconds)
            {
                // Hadisə DONMA BOYUNCA bir dəfə yayılır — hər 2 saniyədə bir təkrar
                // xəbərdarlıq jurnalı doldurar və siqnalı boğardı.
                if (Interlocked.Exchange(ref _frozen, 1) == 0)
                {
                    var duration = TimeSpan.FromMilliseconds(silentMs);
                    _log.LogCritical(
                        "UI_THREAD_FROZEN — UI axını {Seconds:F1} saniyədir cavab vermir. "
                        + "Ölçmə AYRI axındandır (bax MainThreadWatchdog).",
                        duration.TotalSeconds);
                    FreezeStateChanged?.Invoke(this, new UiFreezeEventArgs(duration, recovered: false));
                }
            }

            // Ping növbəyə qoyulur. UI donubsa bu delegat SADƏCƏ NÖVBƏDƏ QALIR — məhz
            // buna görə pong vaxtı yenilənmir və müddət düzgün ölçülür.
            _postToUiThread(OnPong);
        }
        catch (Exception ex)
        {
            // Nəzarətçinin özü heç vaxt prosesi sındırmamalıdır — o, diaqnostika alətidir.
            _log.LogError(ex, "UI_WATCHDOG_PROBE_FAILED");
        }
        finally
        {
            Interlocked.Exchange(ref _probeGate, 0);
        }
    }

    private void OnPong()
    {
        var now = _monotonicMs();
        var previous = Interlocked.Exchange(ref _lastPongMs, now);

        if (Interlocked.Exchange(ref _frozen, 0) == 1)
        {
            var duration = TimeSpan.FromMilliseconds(now - previous);
            _log.LogWarning("UI_THREAD_RECOVERED — donma {Seconds:F1} saniyə çəkdi.",
                duration.TotalSeconds);
            FreezeStateChanged?.Invoke(this, new UiFreezeEventArgs(duration, recovered: true));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _timer?.Dispose();
        _timer = null;
    }
}
