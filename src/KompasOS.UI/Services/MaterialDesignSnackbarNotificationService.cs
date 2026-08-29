using System;
using System.Threading.Tasks;
using System.Windows;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Services;

/// <summary>
/// <see cref="INotificationService"/>-in MDT <see cref="SnackbarMessageQueue"/>
/// üzərində implementasiyası. Queue Shell-də tək dənə saxlanılır və MainWindow-un
/// alt hissəsindəki <see cref="Snackbar"/> ona bind olunur.
///
/// Səviyyə (success/error/info) hazırda snackbar rəngi ilə fərqləndirilmir —
/// MDT default snackbar-i tema-nın Primary rəngindədir. Səviyyə tone-larını
/// gələcəkdə tətbiq etmək üçün message-ə prefix qoyulub: "✓ ", "⚠ ", "ⓘ ".
/// (Ekran-oxuyucular üçün UI-a əlavə struktur eskiz kimi kifayət edir; vizual
/// custom tone-lar Snackbar template dəyişikliyi tələb edir və Wave 12-yə saxlanılıb.)
/// </summary>
public sealed class MaterialDesignSnackbarNotificationService : INotificationService
{
    private readonly SnackbarMessageQueue _queue;

    public MaterialDesignSnackbarNotificationService(SnackbarMessageQueue queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public Task ShowSuccessAsync(string message, TimeSpan? duration = null)
        => EnqueueAsync("✓ " + message, duration);

    public Task ShowErrorAsync(string message, TimeSpan? duration = null)
        => EnqueueAsync("⚠ " + message, duration);

    public Task ShowInfoAsync(string message, TimeSpan? duration = null)
        => EnqueueAsync("ⓘ " + message, duration);

    private Task EnqueueAsync(string message, TimeSpan? duration)
    {
        // SnackbarMessageQueue öz-özü UI thread-ə marshaling-i edir; buradan
        // yenə də Dispatcher-ə keçirik ki, ilkin çağırış background-dan gələndə
        // WPF-in tələb etdiyi kimi kontekst təmiz qalsın.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Enqueue(message, duration);
            return Task.CompletedTask;
        }
        return dispatcher.InvokeAsync(() => Enqueue(message, duration)).Task;
    }

    private void Enqueue(string message, TimeSpan? duration)
    {
        if (duration is { } d)
            _queue.Enqueue(message, null, null, null, false, false, d);
        else
            _queue.Enqueue(message);
    }
}
