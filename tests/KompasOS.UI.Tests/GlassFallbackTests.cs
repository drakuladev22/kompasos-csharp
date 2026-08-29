using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using KompasOS.UI.Controls.LiquidGlass;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Faza 8 — Liquid Glass fallback regression testləri.
/// PerformanceMonitor 45 FPS altına düşdükdə GlassPanel-in <c>IsForcedSolid</c> true olur;
/// FPS bərpa olduqda false-a qayıdır. Toast avtomatik dismiss olur.
/// </summary>
public class GlassFallbackTests
{
    [Fact]
    public void PerformanceMonitor_TracksFps_WithEWMA()
    {
        // Synthetic 60 FPS-lik kadr müddətlərini feed edirik — EWMA cəhdi 60-a yaxın olmalıdır.
        using var monitor = new PerformanceMonitor();
        for (int i = 0; i < 40; i++)
            monitor.SampleFrame(TimeSpan.FromMilliseconds(1000.0 / 60.0));
        Assert.InRange(monitor.CurrentFps, 55.0, 65.0);

        // 20 FPS-lik yavaş kadrlar — EWMA aşağı düşməlidir.
        for (int i = 0; i < 40; i++)
            monitor.SampleFrame(TimeSpan.FromMilliseconds(50));
        Assert.InRange(monitor.CurrentFps, 18.0, 28.0);
    }

    [Fact]
    public void GlassPanel_WhenFpsBelow45_SetsForcedSolidTrue() => Sta.Run(() =>
    {
        var monitor = new PerformanceMonitor();
        LiquidGlassRuntime.PerformanceMonitor = monitor;
        try
        {
            // 20 FPS-ə salıb 2+ san "sustained" hala gətir (IsReducedGlassRequested-in tələbidir).
            for (int i = 0; i < 60; i++)
                monitor.SampleFrame(TimeSpan.FromMilliseconds(50));
            Thread.Sleep(2100);
            Assert.True(monitor.IsReducedGlassRequested);

            var panel = new GlassPanel();
            PumpDispatcher();
            Assert.True(panel.IsForcedSolid);
        }
        finally
        {
            monitor.Dispose();
            LiquidGlassRuntime.PerformanceMonitor = null;
        }
    });

    [Fact]
    public void GlassPanel_WhenFpsRecovers_ClearsForcedSolid() => Sta.Run(() =>
    {
        var monitor = new PerformanceMonitor();
        LiquidGlassRuntime.PerformanceMonitor = monitor;
        try
        {
            // Əvvəl aşağı sal — sonra 60 FPS-ə bərpa et.
            for (int i = 0; i < 60; i++)
                monitor.SampleFrame(TimeSpan.FromMilliseconds(50));
            Thread.Sleep(2100);
            Assert.True(monitor.IsReducedGlassRequested);

            var panel = new GlassPanel();
            PumpDispatcher();
            Assert.True(panel.IsForcedSolid);

            for (int i = 0; i < 60; i++)
                monitor.SampleFrame(TimeSpan.FromMilliseconds(1000.0 / 60.0));
            PumpDispatcher();
            Assert.False(monitor.IsReducedGlassRequested);
            Assert.False(panel.IsForcedSolid);
        }
        finally
        {
            monitor.Dispose();
            LiquidGlassRuntime.PerformanceMonitor = null;
        }
    });

    [Fact]
    public void GlassToast_DisposesAfterDuration() => Sta.Run(() =>
    {
        var toast = new GlassToast
        {
            Message = "test",
            Duration = TimeSpan.FromMilliseconds(80),
        };

        bool dismissed = false;
        toast.Dismissed += (_, _) => dismissed = true;

        toast.Show();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (!dismissed && DateTime.UtcNow < deadline)
        {
            PumpDispatcher();
            Thread.Sleep(20);
        }
        Assert.True(dismissed, "Toast öz Duration-ından sonra Dismissed event fire etməli idi.");
    });

    private static void PumpDispatcher()
    {
        // WPF DoubleAnimation.Completed və DispatcherTimer.Tick-i pump etmək üçün.
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
