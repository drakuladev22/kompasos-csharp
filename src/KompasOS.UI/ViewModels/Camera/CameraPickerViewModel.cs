using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Devices;
using KompasOS.Infrastructure.FaceControl;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Camera;

/// <summary>
/// SPEC — Kamera seçimi ekranının ViewModel-i:
/// <list type="bullet">
/// <item>Cihazları <see cref="ICameraDeviceEnumerator"/>-lə sadalayır.</item>
/// <item>Seçilmiş cihazın canlı önbaxışını göstərir — hər cihaz üçün AYRI qısa-ömürlü
/// <see cref="CameraManager"/> instansı yaradılır və istifadəçi başqa cihaza keçəndə
/// tam <c>DisposeAsync</c> olunur (native handle sızması yoxdur).</item>
/// <item>Seçimi <see cref="ICameraSelectionStore"/>-a yazır. Növbəti tətbiq açılışında
/// yeni indeks tətbiq olunur (mövcud <see cref="CameraManager"/> singleton-ı isti-swap
/// olunmur — indeksin dəyişməsi restart tələb edir; snackbar bunu bildirir).</item>
/// </list>
/// </summary>
public partial class CameraPickerViewModel : ObservableObject, IDisposable
{
    private readonly ICameraDeviceEnumerator _enumerator;
    private readonly ICameraSelectionStore _store;
    private readonly ILoggerFactory _loggerFactory;
    private readonly INotificationService _notifications;
    private readonly ILogger<CameraPickerViewModel> _log;

    private CameraManager? _previewManager;
    private CancellationTokenSource? _previewCts;
    private int? _previewingIndex;

    [ObservableProperty] private CameraDeviceItemVM? _selectedDevice;
    [ObservableProperty] private WriteableBitmap? _previewBitmap;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _hasDevices;

    public ObservableCollection<CameraDeviceItemVM> Cameras { get; } = new();

    public CameraPickerViewModel(
        ICameraDeviceEnumerator enumerator,
        ICameraSelectionStore store,
        ILoggerFactory loggerFactory,
        INotificationService notifications,
        ILogger<CameraPickerViewModel> log)
    {
        _enumerator = enumerator;
        _store = store;
        _loggerFactory = loggerFactory;
        _notifications = notifications;
        _log = log;
    }

    partial void OnSelectedDeviceChanged(CameraDeviceItemVM? value)
    {
        // Cihaz dəyişir → köhnə preview manager-i tamamilə söndür (native handle sızmasın),
        // yenisi üçün yeni instans qur. Bütün əməliyyat UI thread-də başlayır; preview
        // yeniləmələri isə ViewModel-də Dispatcher-lə marshalinq olunur.
        _ = SwitchPreviewAsync(value?.Index);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Kameralar axtarılır…";
            var previouslySelected = SelectedDevice?.Index ?? await _store.GetSelectedIndexAsync();

            var list = await _enumerator.EnumerateAsync();
            var current = await _store.GetSelectedIndexAsync();
            RebuildList(list, current);

            HasDevices = Cameras.Count > 0;
            StatusMessage = HasDevices
                ? $"{Cameras.Count} kamera tapıldı."
                : "Sistemdə heç bir kamera aşkarlanmadı.";

            // Seçimi bərpa et (əgər eyni index-li cihaz varsa), yoxsa aktivi seç.
            SelectedDevice = FindByIndex(previouslySelected) ?? FindByIndex(current) ?? FirstOrNull();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kamera sadalama uğursuz oldu");
            StatusMessage = "Xəta: kameralar sadalanmadı.";
            await _notifications.ShowErrorAsync("Kamera siyahısı alına bilmədi.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var selected = SelectedDevice;
        if (selected is null)
        {
            await _notifications.ShowInfoAsync("Əvvəlcə kamera seçin.");
            return;
        }
        try
        {
            IsBusy = true;
            await _store.SetSelectedIndexAsync(selected.Index);
            foreach (var c in Cameras) c.IsSaved = c.Index == selected.Index;
            StatusMessage = $"Seçim yadda saxlandı: {selected.FriendlyName}.";
            await _notifications.ShowSuccessAsync(
                "Kamera seçildi. Tam təsir üçün tətbiqi yenidən açın.");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kamera seçimi yazıla bilmədi");
            await _notifications.ShowErrorAsync("Seçim yadda saxlanılmadı.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Close()
    {
        // View-un öz Unloaded hadisəsi Dispose-u çağırır; bu yalnız «Bağla» düyməsi üçün
        // izahedici status mesajıdır — Shell-ə keçidi View tərəfi idarə edir.
        StatusMessage = "Bağlanır…";
    }

    private CameraDeviceItemVM? FindByIndex(int index)
    {
        foreach (var c in Cameras) if (c.Index == index) return c;
        return null;
    }

    private CameraDeviceItemVM? FirstOrNull() => Cameras.Count > 0 ? Cameras[0] : null;

    private void RebuildList(IReadOnlyList<CameraDevice> devices, int savedIndex)
    {
        Cameras.Clear();
        foreach (var d in devices)
        {
            Cameras.Add(new CameraDeviceItemVM
            {
                Index = d.Index,
                FriendlyName = d.FriendlyName,
                DevicePath = d.DevicePath,
                IsSystemDefault = d.IsDefault,
                IsSaved = d.Index == savedIndex,
            });
        }
    }

    private async Task SwitchPreviewAsync(int? newIndex)
    {
        if (_previewingIndex == newIndex) return;
        await StopPreviewAsync();
        if (newIndex is null) return;

        _previewingIndex = newIndex;
        _previewCts = new CancellationTokenSource();
        var token = _previewCts.Token;
        var idx = newIndex.Value;
        _previewManager = new CameraManager(_loggerFactory.CreateLogger<CameraManager>(), idx);
        _ = Task.Run(() => PreviewLoopAsync(_previewManager, idx, token));
    }

    private async Task PreviewLoopAsync(CameraManager manager, int index, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                CameraFrame? frame = null;
                try
                {
                    frame = await manager.CaptureAsync(TimeSpan.FromMilliseconds(800), token);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _log.LogDebug(ex, "Preview capture xətası (idx={Idx})", index);
                }

                if (token.IsCancellationRequested) return;
                if (frame is not null)
                {
                    var f = frame;
                    // Bitmap UI thread-də yaradılmalıdır (WriteableBitmap DispatcherObject-dir).
                    Application.Current?.Dispatcher.Invoke(() => WritePreview(f));
                }
                await Task.Delay(TimeSpan.FromMilliseconds(120), token).ContinueWith(_ => { });
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Preview loop dayandı (idx={Idx})", index);
        }
    }

    private void WritePreview(CameraFrame frame)
    {
        if (PreviewBitmap is null
            || PreviewBitmap.PixelWidth != frame.Width
            || PreviewBitmap.PixelHeight != frame.Height)
        {
            PreviewBitmap = new WriteableBitmap(
                frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        }
        var stride = frame.Width * 4;
        PreviewBitmap.WritePixels(
            new Int32Rect(0, 0, frame.Width, frame.Height),
            frame.Bgra, stride, 0);
    }

    private async Task StopPreviewAsync()
    {
        var cts = _previewCts;
        var mgr = _previewManager;
        _previewCts = null;
        _previewManager = null;
        _previewingIndex = null;

        try { cts?.Cancel(); } catch { /* swallow */ }
        if (mgr is not null)
        {
            try { await mgr.DisposeAsync(); }
            catch (Exception ex) { _log.LogDebug(ex, "Preview manager dispose xətası"); }
        }
        cts?.Dispose();
        Application.Current?.Dispatcher.Invoke(() => PreviewBitmap = null);
    }

    public void Dispose()
    {
        // Fire-and-forget shutdown — Dispose sinxrondur, amma StopPreviewAsync-ı gözləyirik
        // ki, native VideoCapture handle-i sızmasın (Python-era use-after-free bug-un ekvivalenti).
        try
        {
            StopPreviewAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "CameraPickerViewModel dispose xətası");
        }
    }
}

public partial class CameraDeviceItemVM : ObservableObject
{
    public int Index { get; init; }
    public string FriendlyName { get; init; } = string.Empty;
    public string? DevicePath { get; init; }
    public bool IsSystemDefault { get; init; }

    [ObservableProperty] private bool _isSaved;

    public string DisplayIndex => $"#{Index}";
}
