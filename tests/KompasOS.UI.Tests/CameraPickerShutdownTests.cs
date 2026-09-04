using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Devices;
using KompasOS.Infrastructure.FaceControl;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Camera;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-09 — kamera seçimi ekranının SÖNDÜRÜLMƏSİ.
///
/// <para>
/// Bu, yarış deyildi: önbaxış aktiv olan HƏR çıxışda baş verən determinist donma idi.
/// <c>Unloaded</c> (UI thread) → <c>Dispose()</c> → <c>StopPreviewAsync().GetAwaiter().GetResult()</c>
/// → daxildəki <c>await</c> davamını məhz həmin bloklanmış Dispatcher-ə göndərirdi.
/// Nəticə: bütün tətbiq əbədi donur. Python versiyasını tərk etməyə məcbur edən simptomun
/// eynisi (CLAUDE.md).
/// </para>
///
/// <para>
/// İki AYRI invariant yoxlanılır, çünki onları iki AYRI dəyişiklik pozur:
/// <list type="number">
/// <item>söndürmə çağırışı UI thread-ini BLOKLAMIR (sinxron gözləmə yoxdur);</item>
/// <item>söndürmə UI thread pump etmədən BAŞA ÇATIR (davamlar Dispatcher-ə asılı qalmır —
/// yəni <c>ConfigureAwait(false)</c> yerindədir).</item>
/// </list>
/// </para>
/// </summary>
public class CameraPickerShutdownTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// «Ekranı bağla» → UI thread DƏRHAL azad olur.
    ///
    /// <para>
    /// <b>Seans burada QƏSDƏN «Dispatcher-ə bağlıdır»</b>: onun söndürülməsi yalnız UI
    /// növbəsi işlənəndə tamamlanır. Köhnə kodun ölümcül kombinasiyası məhz bu idi —
    /// sinxron <c>Dispose</c> UI thread-ini gözlətməyə qoyur, gözlənilən iş isə həmin
    /// thread-dən asılıdır. Nəticə: özü-özünü gözləyən thread, yəni donmuş tətbiq.
    /// Söndürməni BAŞLADIB dərhal qayıtmaq bu düyünü prinsipial olaraq açır — seansın
    /// daxili necə yazıldığından asılı olmayaraq.
    /// </para>
    /// </summary>
    [Fact]
    public void Closing_the_screen_does_not_block_the_ui_thread()
    {
        var elapsed = TimeSpan.MaxValue;
        var returned = new ManualResetEventSlim();

        RunOnFakeUiThread(new DispatcherBoundPreviewSession(), (vm, ctx) =>
        {
            StartPreview(vm, ctx);

            // View-un `Unloaded` handler-inin etdiyi şey — UI thread-də, sinxron.
            var sw = Stopwatch.StartNew();
            vm.BeginShutdown();
            elapsed = sw.Elapsed;
            returned.Set();
        });

        Assert.True(
            returned.Wait(Patience),
            "Söndürmə UI thread-ini bloklayıb — ekranı bağlayan istifadəçi üçün bu, donmuş tətbiqdir.");
        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"Söndürmə {elapsed.TotalMilliseconds:F0} ms bloklayıb.");
    }

    /// <summary>
    /// Söndürmə UI növbəsi İŞLƏNMƏDƏN başa çatmalıdır.
    /// <para>
    /// Ssenari köhnə çökmənin özüdür: UI thread nəticəni gözləyir və eyni vaxtda
    /// davamları icra edə bilmir. <c>StopPreviewAsync</c> daxilindəki <c>await</c>
    /// Dispatcher-ə qayıtmağa çalışsaydı, bu test 5 saniyə gözləyib uğursuz olardı.
    /// </para>
    /// </summary>
    [Fact]
    public void Shutdown_completes_even_when_the_ui_queue_is_never_pumped()
    {
        var completed = false;
        var finished = new ManualResetEventSlim();

        RunOnFakeUiThread(new FakePreviewSession(), (vm, ctx) =>
        {
            StartPreview(vm, ctx);

            // UI thread NƏTİCƏNİ GÖZLƏYİR və bu müddətdə heç nə pump etmir.
            // xUnit1031 (bloklayıcı gözləmə) burada QƏSDƏNDİR: yoxlanılan ssenari məhz
            // budur — bloklama deadlock YARATMAMALIDIR.
#pragma warning disable xUnit1031
            var shutdown = vm.DisposeAsync().AsTask();
            completed = shutdown.Wait(Patience);
#pragma warning restore xUnit1031
            finished.Set();
        });

        Assert.True(finished.Wait(Patience + TimeSpan.FromSeconds(2)), "Test thread-i ilişib qalıb.");
        Assert.True(
            completed,
            "Söndürmə tamamlanmadı — davam UI Dispatcher-ə göndərilib, o isə gözləmədə bloklanıb (K-09 deadlock).");
    }

    /// <summary>Söndürmə native seansı HƏQİQƏTƏN buraxır — donma həlli sızma yaratmır.</summary>
    [Fact]
    public async Task Shutdown_releases_the_native_preview_session()
    {
        var (vm, session) = Build();
        await vm.RefreshAsync();
        Assert.NotNull(vm.SelectedDevice);
        for (var i = 0; i < 100 && !session.Created; i++) await Task.Delay(10);
        Assert.True(session.Created, "Önbaxış seansı qurulmayıb — test qoşqusu səhvdir.");

        await vm.DisposeAsync();

        Assert.True(session.Disposed, "Önbaxış seansı buraxılmayıb — native handle sızması.");
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    /// <summary>Önbaxışı başladır və seansın həqiqətən qurulduğunu təsdiqləyir.</summary>
    private static void StartPreview(CameraPickerViewModel vm, DispatcherLikeSynchronizationContext ctx)
    {
        var refresh = vm.RefreshAsync();
        Assert.True(
            ctx.PumpUntil(() => refresh.IsCompleted && vm.SelectedDevice is not null, Patience),
            "Kamera siyahısı yüklənmədi — test qoşqusu səhvdir.");
    }

    /// <summary>
    /// Test bədənini WPF UI thread-inə bənzər mühitdə icra edir: öz
    /// <see cref="SynchronizationContext"/>-i var və o, YALNIZ açıq şəkildə pump ediləndə
    /// işləyir. Thread background-dur — kod ilişsə test uğursuz olur, proses asılı qalmır.
    /// </summary>
    private static void RunOnFakeUiThread(
        ICameraPreviewSession session,
        Action<CameraPickerViewModel, DispatcherLikeSynchronizationContext> body)
    {
        var vm = Build(session);
        var ctx = new DispatcherLikeSynchronizationContext();

        var t = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(ctx);
            body(vm, ctx);
        })
        { IsBackground = true };
        t.Start();
    }

    private static (CameraPickerViewModel Vm, FakePreviewSession Session) Build()
    {
        var session = new FakePreviewSession();
        return (Build(session), session);
    }

    private static CameraPickerViewModel Build(ICameraPreviewSession session)
    {
        var vm = new CameraPickerViewModel(
            new FakeEnumerator(),
            new FakeSelectionStore(),
            NullLoggerFactory.Instance,
            new SilentNotifications(),
            NullLogger<CameraPickerViewModel>.Instance)
        {
            PreviewSessionFactory = _ =>
            {
                if (session is FakePreviewSession fake) fake.Created = true;
                return session;
            },
        };
        return vm;
    }

    /// <summary>
    /// Saxta önbaxış seansı.
    /// <para>
    /// <b>Söndürmə QƏSDƏN asinxrondur</b> (fon thread-də tamamlanır): sinxron tamamlansaydı
    /// heç bir davam Dispatcher-ə göndərilməzdi və test heç nə sübut etməzdi.
    /// </para>
    /// <para>
    /// <b>Daxildə <c>ConfigureAwait(false)</c> var</b> — real <see cref="CameraManager"/>
    /// də belədir (<c>await _worker.ConfigureAwait(false)</c>). Beləliklə test YALNIZ
    /// ViewModel-in öz <c>await</c>-lərini ölçür: seansın davranışı sabit saxlanılır.
    /// </para>
    /// </summary>
    private sealed class FakePreviewSession : ICameraPreviewSession
    {
        public bool Created { get; set; }
        public bool Disposed { get; private set; }

        public Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult<CameraFrame?>(null);

        public async ValueTask DisposeAsync()
        {
            await Task.Run(() => Thread.Sleep(20)).ConfigureAwait(false);
            Disposed = true;
        }
    }

    /// <summary>
    /// Söndürülməsi UI növbəsindən ASILI olan seans: daxildəki <c>await</c> qəsdən
    /// <c>ConfigureAwait(false)</c>-suzdur, ona görə davamı cari
    /// <see cref="SynchronizationContext"/>-ə göndərilir və yalnız növbə işlənəndə icra olunur.
    /// <para>
    /// Bu, K-09-un ƏSL forması idi: UI thread söndürməni gözləyir, söndürmə isə UI thread-i
    /// gözləyir. ViewModel seansın daxilinə təsir edə bilmir — yeganə müdafiə UI thread-i
    /// HEÇ VAXT gözlətməməkdir.
    /// </para>
    /// </summary>
    private sealed class DispatcherBoundPreviewSession : ICameraPreviewSession
    {
        public Task<CameraFrame?> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult<CameraFrame?>(null);

        public async ValueTask DisposeAsync() => await Task.Run(() => Thread.Sleep(20));
    }

    private sealed class FakeEnumerator : ICameraDeviceEnumerator
    {
        public Task<IReadOnlyList<CameraDevice>> EnumerateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CameraDevice>>(new[]
            {
                new CameraDevice(0, "Test kamera", "\\\\?\\test", true),
            });
    }

    private sealed class FakeSelectionStore : ICameraSelectionStore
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
