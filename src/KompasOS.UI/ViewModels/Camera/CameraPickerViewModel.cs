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
///
/// <para>
/// <b>Söndürmə UI thread-i BLOKLAMIR (K-09).</b> Əvvəlki versiyada
/// <c>Dispose()</c> → <c>StopPreviewAsync().GetAwaiter().GetResult()</c> idi: UI thread
/// nəticəni gözləyərkən <c>await</c>-in davamı məhz həmin (bloklanmış) Dispatcher-ə
/// göndərilirdi → önbaxış aktiv olan HƏR çıxışda bütün tətbiq əbədi donurdu. İndi
/// söndürmə tam asinxrondur: <see cref="DisposeAsync"/> gözlənilə bilər,
/// <see cref="BeginShutdown"/> isə sinxron kontekstlərdən (View-un <c>Unloaded</c>-i,
/// DI konteynerinin <c>Dispose()</c>-u) heç nə bloklamadan çağırılır.
/// </para>
/// </summary>
public partial class CameraPickerViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly ICameraDeviceEnumerator _enumerator;
    private readonly ICameraSelectionStore _store;
    private readonly INotificationService _notifications;
    private readonly ILogger<CameraPickerViewModel> _log;

    private ICameraPreviewSession? _previewManager;
    private CancellationTokenSource? _previewCts;
    private int? _previewingIndex;
    private Task? _previewLoop;

    /// <summary>
    /// Y-12 — önbaxış keçidlərinin SERİALLAŞDIRICISI.
    ///
    /// <para>
    /// <b>Nə üçün.</b> <c>OnSelectedDeviceChanged</c> «atəşlə-unut» keçid başladır. Əvvəl
    /// <c>_previewingIndex</c> YALNIZ <c>await StopPreviewAsync()</c>-dan SONRA yazılırdı,
    /// ona görə iki sürətli seçim (siyahıda ox düymələri) hər ikisi «artıq bu indeksdəyəm?»
    /// qapısından KEÇİRDİ. Nəticədə iki seans yaranır, <c>_previewManager</c> ikincisi ilə
    /// ÜZƏRİNDƏN YAZILIR və birincini söndürəcək heç kim qalmır: yetim <see cref="CameraManager"/>
    /// öz worker sapı ilə əbədi kadr oxuyur, native <c>VideoCapture</c> handle-ı buraxılmır —
    /// növbəti instans kameranı ÜMUMİYYƏTLƏ aça bilmir.
    /// </para>
    ///
    /// <para>
    /// Bu, Python versiyasında <c>RLock</c> ilə seriallaşdırılan sinifdir; C#-da qoruma
    /// düşmüşdü (CLAUDE.md: konkurrensiya bilinən həssas sahədir).
    /// </para>
    /// </summary>
    private readonly SemaphoreSlim _switchGate = new(1, 1);

    /// <summary>Sonuncu keçid istəyinin nömrəsi — qapıda gözləyən köhnə istəklər buraxılır.</summary>
    private int _switchSequence;

    /// <summary>
    /// Söndürmə dövrü. <b>Sadə <c>_disposed</c> bayrağı QƏSDƏN İŞLƏDİLMİR:</b> ekran
    /// <c>Unloaded</c>-də söndürülür, sonra isə eyni (singleton) ViewModel yenidən
    /// <c>Loaded</c> olur. Bayraq birdəfəlik olsaydı, kamera seçimi ekranı İKİNCİ açılışda
    /// heç vaxt önbaxış göstərməzdi. Dövr nömrəsi isə yalnız «söndürmə ilə YARIŞAN» keçidi
    /// ləğv edir, sonrakı açılışı yox.
    /// </summary>
    private int _shutdownEpoch;

    /// <summary>
    /// Önbaxış seansını quran fabrik. Prodda real <see cref="CameraManager"/>; testdə
    /// saxta seans — söndürmə axınının UI thread-i bloklamadığı kamerasız yoxlanılır.
    /// </summary>
    internal Func<int, ICameraPreviewSession> PreviewSessionFactory { get; set; }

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
        _notifications = notifications;
        _log = log;
        PreviewSessionFactory = idx => new CameraManagerPreviewSession(loggerFactory, idx);
    }

    partial void OnSelectedDeviceChanged(CameraDeviceItemVM? value)
    {
        // Cihaz dəyişir → köhnə preview manager-i tamamilə söndür (native handle sızmasın),
        // yenisi üçün yeni instans qur. Bütün əməliyyat UI thread-də başlayır; preview
        // yeniləmələri isə ViewModel-də Dispatcher-lə marshalinq olunur.
        // «Atəşlə-unut», LAKİN guard-lı: bu, property setter-indən çağırılır və istisna
        // sızsa müşahidə olunmayan Task kimi sükutla itərdi.
        _ = SwitchPreviewSafeAsync(value?.Index);
    }

    private async Task SwitchPreviewSafeAsync(int? newIndex)
    {
        try { await SwitchPreviewAsync(newIndex).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Önbaxış cihazı dəyişdirilmədi (idx={Idx})", newIndex);
            SetStatus("Önbaxış açılmadı — kamera başqa proqram tərəfindən tutulub ola bilər.");
        }
    }

    /// <summary>
    /// UI-bağlı mətni İSTƏNİLƏN thread-dən təyin edir. Söndürmə axını qəsdən UI thread-dən
    /// qopur (K-09), ona görə status yazısı geri marshal edilməlidir.
    /// </summary>
    private void SetStatus(string message)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) { StatusMessage = message; return; }
        dispatcher.InvokeAsync(() => StatusMessage = message);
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

    /// <summary>
    /// Y-12 — cihaz keçidi. Bütün gövdə <see cref="_switchGate"/> altındadır: eyni anda
    /// YALNIZ BİR keçid işləyir, ona görə «yoxla → dayandır → başlat» ardıcıllığı bölünmür.
    /// </summary>
    private async Task SwitchPreviewAsync(int? newIndex)
    {
        var sequence = Interlocked.Increment(ref _switchSequence);
        var epoch = Volatile.Read(ref _shutdownEpoch);

        await _switchGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Qapıda gözləyərkən daha yeni seçim gəldisə bu istək KÖHNƏLİB. Kameranı boş
            // yerə açıb-bağlamırıq — sonuncu istək onsuz da doğru cihazı quracaq.
            if (Volatile.Read(ref _switchSequence) != sequence) return;

            // Gözləyərkən ekran bağlanıbsa YENİ seans açılmamalıdır: onu söndürəcək heç kim
            // qalmazdı və məhz bu, yetim native handle-dır.
            if (Volatile.Read(ref _shutdownEpoch) != epoch) return;

            if (_previewingIndex == newIndex) return;

            await StopPreviewCoreAsync().ConfigureAwait(false);
            if (newIndex is null) return;

            var idx = newIndex.Value;
            var cts = new CancellationTokenSource();
            var session = PreviewSessionFactory(idx);

            _previewingIndex = idx;
            _previewCts = cts;
            _previewManager = session;
            _previewLoop = Task.Run(() => PreviewLoopAsync(session, idx, cts.Token));
        }
        finally { _switchGate.Release(); }
    }

    private async Task PreviewLoopAsync(ICameraPreviewSession manager, int index, CancellationToken token)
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
                    //
                    // Y-12: BLOKLAYAN `Invoke` DEYİL, `InvokeAsync`. Söndürmə indi bu döngünün
                    // bitməsini GÖZLƏYİR (yetim seans qalmasın deyə); sinxron `Invoke` saxlasaydıq
                    // və UI thread məşğul olsaydı, döngü orada dayanar, söndürmə də onu gözlərdi —
                    // yəni K-09 donmasını arxa qapıdan geri gətirərdik.
                    // Kadr buferi hər çağırışda YENİ massivdir (CameraManager `new byte[...]`),
                    // ona görə təxirə salınmış yazı köhnə/təkrar istifadə olunan buferə düşmür.
                    Application.Current?.Dispatcher.InvokeAsync(() => WritePreview(f));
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

    /// <summary>
    /// Önbaxışı tam söndürür.
    /// <para>
    /// <b>Hər <c>await</c> qəsdən <c>ConfigureAwait(false)</c>-dur (K-09).</b> Bu metod
    /// UI thread-də başlaya bilər; davamı Dispatcher-ə qaytarsaydıq və çağıran nəticəni
    /// gözləsəydi (sinxron <c>Dispose</c>), thread özü-özünü gözləyərdi. Bitmap sıfırlaması
    /// isə əksinə — UI thread TƏLƏB EDİR, ona görə bloklamayan <c>InvokeAsync</c> ilə geri
    /// marshal olunur.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <b>Yalnız <see cref="_switchGate"/> tutulduqda çağırılır</b> — sahələrin oxunub
    /// sıfırlanması bölünməz olsun deyə. Qapını özü almır: onu alan çağıranlardır
    /// (<see cref="SwitchPreviewAsync"/>, <see cref="ShutdownAsync"/>).
    /// </remarks>
    private async Task StopPreviewCoreAsync()
    {
        var cts = _previewCts;
        var mgr = _previewManager;
        var loop = _previewLoop;
        _previewCts = null;
        _previewManager = null;
        _previewLoop = null;
        _previewingIndex = null;

        try { cts?.Cancel(); } catch { /* swallow */ }

        // Y-12: kadr döngüsü seansı BURAXMAZDAN ƏVVƏL bitməlidir. Əks halda döngü artıq
        // dispose olunmuş native `VideoCapture`-dən oxumağa çalışa bilər — bu, Python
        // versiyasındakı use-after-free sinfidir.
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (Exception ex) { _log.LogDebug(ex, "Preview loop bitirilərkən xəta"); }
        }

        if (mgr is not null)
        {
            try { await mgr.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log.LogDebug(ex, "Preview manager dispose xətası"); }
        }
        cts?.Dispose();
        Application.Current?.Dispatcher.InvokeAsync(() => PreviewBitmap = null);
    }

    /// <summary>
    /// Sinxron kontekstlərdən (View-un <c>Unloaded</c>-i, DI konteynerinin <c>Dispose()</c>-u)
    /// söndürməni BAŞLADIR və dərhal qayıdır. Gözləmək yoxdur — gözləmək K-09 deadlock-udur.
    /// </summary>
    public void BeginShutdown() => _ = ShutdownAsync();

    /// <summary>Sinxron <c>Dispose</c> yalnız <see cref="BeginShutdown"/>-dur — heç nə bloklamır.</summary>
    public void Dispose() => BeginShutdown();

    public async ValueTask DisposeAsync() => await ShutdownAsync().ConfigureAwait(false);

    /// <summary>
    /// Tam guard-lı söndürmə — heç vaxt istisna sızdırmır.
    ///
    /// <para>
    /// Y-12: dövr nömrəsi qapını almazdan ƏVVƏL artırılır, söndürmənin özü isə qapı altında
    /// icra olunur. Beləliklə: (a) qapıda gözləyən keçidlər yeni seans AÇMIR, (b) qapını
    /// artıq tutmuş keçid işini bitirir və söndürmə onun yaratdığı seansı da buraxır —
    /// heç bir instans nəzarətsiz qalmır.
    /// </para>
    /// </summary>
    private async Task ShutdownAsync()
    {
        Interlocked.Increment(ref _shutdownEpoch);
        try
        {
            await _switchGate.WaitAsync().ConfigureAwait(false);
            try { await StopPreviewCoreAsync().ConfigureAwait(false); }
            finally { _switchGate.Release(); }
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
