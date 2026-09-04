using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Devices;
using KompasOS.Infrastructure.FaceControl;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Camera;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-12 — kamera keçidi yarışı və NATIVE HANDLE sızması.
///
/// <para>
/// <b>Nə baş verirdi.</b> <c>OnSelectedDeviceChanged</c> «atəşlə-unut» keçid başladır.
/// <c>_previewingIndex</c> yalnız <c>await StopPreviewAsync()</c>-dan SONRA yazıldığı üçün
/// iki sürətli seçim (siyahıda ox düymələri) hər ikisi «artıq bu indeksdəyəm?» qapısından
/// KEÇİRDİ. İki seans yaranırdı, <c>_previewManager</c> ikincisi ilə üzərindən yazılırdı və
/// birincini söndürəcək heç kim qalmırdı: yetim <see cref="CameraManager"/> öz worker sapı
/// ilə əbədi kadr oxuyur, native <c>VideoCapture</c> handle-ı buraxılmır — <b>növbəti
/// instans kameranı ümumiyyətlə aça bilmir</b> (üz nəzarəti işləməz hala düşür).
/// </para>
///
/// <para>
/// Python versiyası bu bölməni <c>RLock</c> ilə seriallaşdırırdı; C#-a keçiddə qoruma
/// düşmüşdü. CLAUDE.md konkurrensiyanı bilinən-həssas sahə elan edir.
/// </para>
/// </summary>
public class CameraPickerSwitchRaceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Sürətli cihaz keçidləri: eyni anda BİRDƏN ÇOX seans canlı olmamalı və söndürmədən
    /// sonra HEÇ BİR seans buraxılmamış qalmamalıdır.
    /// </summary>
    [Fact]
    public async Task Rapid_device_switching_never_leaves_an_orphan_camera_session()
    {
        var factory = new SessionFactory();
        var vm = Build(factory);

        await vm.RefreshAsync();
        Assert.Equal(3, vm.Cameras.Count);

        // Operatorun siyahıda ox düymələri ilə sürətlə gəzməsi.
        for (var pass = 0; pass < 6; pass++)
            vm.SelectedDevice = vm.Cameras[pass % vm.Cameras.Count];

        await vm.DisposeAsync();

        // Yetim seans varsa, onun kadr döngüsü hələ işləyir — ona vaxt veririk ki, test
        // «təsadüfən» keçməsin.
        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline && factory.LiveCount > 0)
            await Task.Delay(20);

        Assert.Equal(0, factory.LiveCount);
        Assert.All(factory.Created, s => Assert.True(
            s.Disposed,
            $"#{s.Index} seansı buraxılmayıb — yetim `VideoCapture` handle-ı qalır və " +
            "kamera növbəti dəfə açıla bilmir."));
        Assert.True(
            factory.MaxConcurrentLive <= 1,
            $"Eyni anda {factory.MaxConcurrentLive} seans canlı olub — keçidlər " +
            "seriallaşdırılmayıb (Y-12).");
    }

    /// <summary>
    /// Ekranın bağlanması (<c>Unloaded</c> → <c>BeginShutdown</c>) UÇUŞDA olan cihaz keçidi
    /// ilə YARIŞA bilər — istifadəçi cihazı seçib dərhal ekranı bağlayır.
    ///
    /// <para>
    /// Söndürmə həmin keçidi «görməsəydi», keçid işini davam etdirib YENİ seans açardı və
    /// onu buraxacaq heç kim qalmazdı: klassik yetim native handle. Ona görə söndürmə eyni
    /// qapıdan keçir — ya keçid ləğv olunur, ya da onun açdığı seans da buraxılır.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Shutdown_racing_with_an_in_flight_switch_leaves_nothing_live()
    {
        var factory = new SessionFactory();
        var vm = Build(factory);
        await vm.RefreshAsync();

        // Keçid UÇUŞDADIR (köhnə seansın söndürülməsi qəsdən dərhal bitmir), ekran isə
        // elə bu anda bağlanır.
        vm.SelectedDevice = vm.Cameras[1];
        await vm.DisposeAsync();

        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline && factory.LiveCount > 0)
            await Task.Delay(20);

        Assert.Equal(0, factory.LiveCount);
        Assert.All(factory.Created, s => Assert.True(
            s.Disposed, $"#{s.Index} seansı yetim qalıb — native handle buraxılmayıb."));
    }

    /// <summary>
    /// Ekran <c>Unloaded</c>-də söndürülür, sonra isə YENİDƏN açıla bilər (view/VM
    /// singleton-dur). Söndürmə birdəfəlik «ölüm bayrağı» olsaydı, kamera seçimi ekranı
    /// ikinci açılışda heç vaxt önbaxış göstərməzdi — ona görə burada bərpa da yoxlanılır.
    /// </summary>
    [Fact]
    public async Task Reopening_the_screen_after_shutdown_starts_a_preview_again()
    {
        var factory = new SessionFactory();
        var vm = Build(factory);

        await vm.RefreshAsync();
        await vm.DisposeAsync();
        var createdBeforeReopen = factory.Created.Count;

        // İkinci açılış: view yenidən `RefreshAsync` çağırır.
        vm.SelectedDevice = null;
        await vm.RefreshAsync();

        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline && factory.Created.Count == createdBeforeReopen)
            await Task.Delay(20);

        Assert.True(
            factory.Created.Count > createdBeforeReopen,
            "Söndürmədən sonra ekran yenidən açılanda önbaxış qurulmadı — «bir dəfə söndür, " +
            "birdəfəlik öldür» davranışı istifadəçi üçün işləməyən kamera ekranıdır.");

        await vm.DisposeAsync();
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private static CameraPickerViewModel Build(SessionFactory factory) =>
        new(new ThreeCameras(),
            new InMemorySelectionStore(),
            NullLoggerFactory.Instance,
            new SilentNotifications(),
            NullLogger<CameraPickerViewModel>.Instance)
        {
            PreviewSessionFactory = factory.Create,
        };

    /// <summary>Yaradılan hər seansı izləyir — canlı say və pik paralellik daxil.</summary>
    private sealed class SessionFactory
    {
        private readonly object _gate = new();
        private int _live;

        public List<TrackedSession> Created { get; } = new();
        public int MaxConcurrentLive { get; private set; }
        public int LiveCount { get { lock (_gate) return _live; } }

        public ICameraPreviewSession Create(int index)
        {
            var session = new TrackedSession(index, this);
            lock (_gate)
            {
                Created.Add(session);
                _live++;
                if (_live > MaxConcurrentLive) MaxConcurrentLive = _live;
            }
            return session;
        }

        internal void Released()
        {
            lock (_gate) _live--;
        }
    }

    /// <summary>
    /// Söndürülməsi QƏSDƏN dərhal bitmir — real <see cref="CameraManager"/> də worker
    /// sapının bitməsini gözləyir. Sinxron dispose yazsaydıq, yarış pəncərəsi bağlanardı
    /// və test heç nə sübut etməzdi.
    /// </summary>
    private sealed class TrackedSession : ICameraPreviewSession
    {
        private readonly SessionFactory _owner;
        private int _disposed;

        public TrackedSession(int index, SessionFactory owner)
        {
            Index = index;
            _owner = owner;
        }

        public int Index { get; }
        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public async Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            await Task.Delay(15).ConfigureAwait(false);
            if (Interlocked.Exchange(ref _disposed, 1) == 0) _owner.Released();
        }
    }

    private sealed class ThreeCameras : ICameraDeviceEnumerator
    {
        public Task<IReadOnlyList<CameraDevice>> EnumerateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CameraDevice>>(new[]
            {
                new CameraDevice(0, "Kamera 0", "\\\\?\\cam0", true),
                new CameraDevice(1, "Kamera 1", "\\\\?\\cam1", false),
                new CameraDevice(2, "Kamera 2", "\\\\?\\cam2", false),
            });
    }

    private sealed class InMemorySelectionStore : ICameraSelectionStore
    {
        private int _index;
        public Task<int> GetSelectedIndexAsync(CancellationToken cancellationToken = default) => Task.FromResult(_index);
        public Task SetSelectedIndexAsync(int index, CancellationToken cancellationToken = default)
        {
            _index = index;
            return Task.CompletedTask;
        }
    }

    private sealed class SilentNotifications : INotificationService
    {
        public Task ShowSuccessAsync(string message, TimeSpan? duration = null) => Task.CompletedTask;
        public Task ShowErrorAsync(string message, TimeSpan? duration = null) => Task.CompletedTask;
        public Task ShowInfoAsync(string message, TimeSpan? duration = null) => Task.CompletedTask;
    }
}
