using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace KompasOS.UI.Services;

/// <summary>
/// <see cref="CompositionTarget.Rendering"/> tick-lərini örnəkləyib EWMA FPS hesablayır.
/// Testabilliyi qorumaq üçün synthetic frame-lər <see cref="SampleFrame"/> ilə də ötürülə bilər.
/// Subscription <see cref="Dispose"/>-da (və ya App.Exit-də) sərbəst buraxılır.
/// </summary>
public sealed class PerformanceMonitor : IPerformanceMonitor
{
    // EWMA hamarlaması — Fluent 2 monitorları ilə eyni sabit. Kiçik α = daha sabit ölçü.
    private const double Alpha = 0.15;
    private const double GlassOffThreshold = 45.0;
    private const double SustainedSeconds = 2.0;

    // FpsChanged yalnız EWMA bu qədər dəyişəndə fire olur (küy azaltmaq üçün).
    private const double FpsChangeThresholdFps = 5.0;

    private readonly EventHandler _renderingHandler;
    private long _lastTicks;
    private double _ewmaFps = 60.0;
    private double _lastReportedFps = 60.0;
    private DateTime? _belowThresholdSince;
    private bool _disposed;

    public PerformanceMonitor()
    {
        _renderingHandler = OnRendering;
        // Test host-da (STA thread, Application.Current null) subscribe etmə — SampleFrame ilə
        // sınaqdan keçirilir. Runtime-da App.OnStartup çağırışında bu şərt hər zaman doğrudur.
        if (Application.Current is not null)
        {
            CompositionTarget.Rendering += _renderingHandler;
        }
    }

    public double CurrentFps => _ewmaFps;

    public event EventHandler<double>? FpsChanged;

    public bool IsReducedGlassRequested
    {
        get
        {
            if (_belowThresholdSince is null) return false;
            return (DateTime.UtcNow - _belowThresholdSince.Value).TotalSeconds >= SustainedSeconds;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var ticks = Stopwatch.GetTimestamp();
        if (_lastTicks == 0)
        {
            _lastTicks = ticks;
            return;
        }

        var deltaSeconds = (double)(ticks - _lastTicks) / Stopwatch.Frequency;
        _lastTicks = ticks;
        if (deltaSeconds <= 0) return;

        SampleFrameInternal(deltaSeconds);
    }

    /// <summary>
    /// Test hook: synthetic frame müddətini (saniyə) ötürüb EWMA-nı irəlilədir.
    /// Runtime-da <see cref="CompositionTarget.Rendering"/> öz-özünə çağırır.
    /// </summary>
    public void SampleFrame(TimeSpan frameDuration) => SampleFrameInternal(frameDuration.TotalSeconds);

    private void SampleFrameInternal(double deltaSeconds)
    {
        if (deltaSeconds <= 0) return;
        var instantFps = 1.0 / deltaSeconds;
        _ewmaFps = (Alpha * instantFps) + ((1 - Alpha) * _ewmaFps);

        // Sustained-below timer-i sample edərkən yeniləyirik ki, "2 saniyəyə" hesablaması
        // frame sampling müddətini əhatə etsin (get-də başlatsaq ilk oxunuş çox tez qayıdır).
        if (_ewmaFps < GlassOffThreshold)
        {
            _belowThresholdSince ??= DateTime.UtcNow;
        }
        else
        {
            _belowThresholdSince = null;
        }

        if (Math.Abs(_ewmaFps - _lastReportedFps) >= FpsChangeThresholdFps)
        {
            _lastReportedFps = _ewmaFps;
            // FpsChanged-i UI-thread-də fire etmək istifadəçini dispatcher marshaling-dən azad edir.
            var handler = FpsChanged;
            if (handler is null) return;
            var d = Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess()) handler(this, _ewmaFps);
            else d.BeginInvoke(new Action(() => handler(this, _ewmaFps)));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Application.Current is not null)
        {
            CompositionTarget.Rendering -= _renderingHandler;
        }
    }
}
