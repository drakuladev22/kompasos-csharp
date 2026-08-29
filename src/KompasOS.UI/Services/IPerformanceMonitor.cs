using System;

namespace KompasOS.UI.Services;

/// <summary>
/// FPS-in EWMA hesablayan singleton monitor. Liquid Glass komponentləri
/// <see cref="IsReducedGlassRequested"/> true olduqda blur-u söndürüb solid fon
/// tətbiq edir (Faza 8 avtomatik fallback qaydası — 45 FPS altında).
/// </summary>
public interface IPerformanceMonitor : IDisposable
{
    /// <summary>Cari EWMA FPS (α = 0.15). Startup-da 60 götürülür.</summary>
    double CurrentFps { get; }

    /// <summary>EWMA ±5 FPS-lik dəyişimdə fire olunur (UI thread-də).</summary>
    event EventHandler<double> FpsChanged;

    /// <summary>Son 2 saniyəlik EWMA 45-dən aşağı olarsa true. Glass fallback siqnalı.</summary>
    bool IsReducedGlassRequested { get; }
}
