using System;
using System.Collections.Generic;
using System.Threading;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-16 — UI donmasının aşkarlanması.
///
/// <para>
/// <b>Nə sınmışdı:</b> yeganə performans ölçəni <c>PerformanceMonitor</c>
/// <c>CompositionTarget.Rendering</c>-ə abunə idi — yəni UI AXININ ÖZÜNDƏ işləyirdi.
/// UI donanda render dövrü də dayanır və monitor susur: ölçmək istədiyimiz hadisə anında
/// alət işləmir.
/// </para>
///
/// <para>
/// Testlər «UI axını» yerinə NÖVBƏ modelindən istifadə edir: sağlam UI ping-i dərhal icra
/// edir, donmuş UI isə onu növbədə saxlayır. Bu, real davranışın dəqiq güzgüsüdür və
/// real vaxt gözləmədən yoxlanır.
/// </para>
/// </summary>
public class MainThreadWatchdogTests
{
    /// <summary>UI axınının modeli — «donmuş» halda gələn iş növbədə qalır.</summary>
    private sealed class FakeUiThread
    {
        private readonly List<Action> _queue = new();

        public bool IsFrozen { get; set; }

        public void Post(Action work)
        {
            if (IsFrozen) _queue.Add(work);
            else work();          // sağlam UI: dərhal icra
        }

        /// <summary>Donma bitir — növbədə qalan bütün işlər icra olunur.</summary>
        public void Thaw()
        {
            IsFrozen = false;
            var pending = _queue.ToArray();
            _queue.Clear();
            foreach (var work in pending) work();
        }
    }

    private sealed class Fixture : IDisposable
    {
        public long NowMs;
        public FakeUiThread Ui { get; } = new();
        public MainThreadWatchdog Watchdog { get; }
        public List<UiFreezeEventArgs> Events { get; } = new();

        /// <summary>UI növbəsi hələ işləyirmi — nizamlı bağlanmanı modelləşdirir.</summary>
        public bool DispatcherAlive = true;

        public Fixture()
        {
            Watchdog = new MainThreadWatchdog(
                Ui.Post, NullLogger<MainThreadWatchdog>.Instance,
                () => Volatile.Read(ref NowMs),
                () => Volatile.Read(ref DispatcherAlive));
            Watchdog.FreezeStateChanged += (_, e) => Events.Add(e);
            Watchdog.Start();
        }

        public void Advance(TimeSpan by) => Interlocked.Add(ref NowMs, (long)by.TotalMilliseconds);

        public void Dispose() => Watchdog.Dispose();
    }

    [Fact]
    public void Healthy_ui_never_raises_a_freeze()
    {
        using var f = new Fixture();

        for (var i = 0; i < 10; i++)
        {
            f.Advance(MainThreadWatchdog.ProbeInterval);
            f.Watchdog.Probe();
        }

        Assert.Empty(f.Events);
        Assert.False(f.Watchdog.IsFrozen);
    }

    /// <summary>
    /// ƏSAS REGRESSİYA: UI donanda nəzarətçi İŞLƏMƏYƏ DAVAM edir və hadisəni yayır.
    /// (Köhnə quruluşda ölçən tərəf ölçülənlə eyni axında idi və heç nə bildirmirdi.)
    /// </summary>
    [Fact]
    public void Frozen_ui_is_detected_after_the_threshold()
    {
        using var f = new Fixture();
        f.Ui.IsFrozen = true;

        // Hədddən qısa müddət — hələ donma sayılmır (ağır ekran keçidi yalançı siqnal verməsin).
        f.Advance(MainThreadWatchdog.FreezeThreshold - TimeSpan.FromSeconds(1));
        f.Watchdog.Probe();
        Assert.Empty(f.Events);

        f.Advance(TimeSpan.FromSeconds(2));
        f.Watchdog.Probe();

        var evt = Assert.Single(f.Events);
        Assert.False(evt.Recovered);
        Assert.True(f.Watchdog.IsFrozen);
    }

    /// <summary>
    /// Hadisə donma BOYUNCA bir dəfə yayılır — hər addımda təkrar xəbərdarlıq jurnalı
    /// doldurar və siqnalı boğardı.
    /// </summary>
    [Fact]
    public void Freeze_is_reported_once_per_episode()
    {
        using var f = new Fixture();
        f.Ui.IsFrozen = true;

        for (var i = 0; i < 5; i++)
        {
            f.Advance(MainThreadWatchdog.FreezeThreshold);
            f.Watchdog.Probe();
        }

        Assert.Single(f.Events);
    }

    [Fact]
    public void Recovery_is_reported_with_the_freeze_duration()
    {
        using var f = new Fixture();
        f.Ui.IsFrozen = true;

        f.Advance(MainThreadWatchdog.FreezeThreshold + TimeSpan.FromSeconds(3));
        f.Watchdog.Probe();
        Assert.Single(f.Events);

        // UI açılır — növbədə qalmış ping-lər icra olunur.
        f.Ui.Thaw();

        Assert.Equal(2, f.Events.Count);
        Assert.True(f.Events[1].Recovered);
        Assert.True(f.Events[1].Duration >= MainThreadWatchdog.FreezeThreshold);
        Assert.False(f.Watchdog.IsFrozen);
    }

    /// <summary>Bərpadan sonra növbəti donma YENİDƏN aşkarlanmalıdır (vəziyyət sıfırlanır).</summary>
    [Fact]
    public void A_second_freeze_after_recovery_is_detected_again()
    {
        using var f = new Fixture();

        f.Ui.IsFrozen = true;
        f.Advance(MainThreadWatchdog.FreezeThreshold);
        f.Watchdog.Probe();
        f.Ui.Thaw();

        f.Ui.IsFrozen = true;
        f.Advance(MainThreadWatchdog.FreezeThreshold);
        f.Watchdog.Probe();

        Assert.Equal(3, f.Events.Count);            // donma, bərpa, donma
        Assert.False(f.Events[2].Recovered);
    }

    /// <summary>
    /// Nəzarətçinin ÖZÜ heç vaxt prosesi sındırmamalıdır — o, diaqnostika alətidir.
    /// UI növbəsinə iş qoyma sınsa belə addım sakit keçir.
    /// </summary>
    [Fact]
    public void Probe_never_throws_even_if_posting_to_the_ui_fails()
    {
        using var watchdog = new MainThreadWatchdog(
            _ => throw new InvalidOperationException("dispatcher bağlanıb"),
            NullLogger<MainThreadWatchdog>.Instance,
            () => 0);
        watchdog.Start();

        watchdog.Probe();   // istisna sızmamalıdır
    }

    [Fact]
    public void Dispose_is_idempotent_and_stops_probing()
    {
        var f = new Fixture();
        f.Dispose();
        f.Dispose();        // ikinci çağırış sınmamalıdır
    }

    // ═══════════ ÇÖKMƏ ≠ DONMA (ölçülmüş hadisə, 2026-09-21) ═══════════
    //
    // Jurnalda səkkiz `UI_THREAD_FROZEN` vardı. Dördü həqiqi donma idi (yükləmə pərdəsinin
    // layout dövrəsi). Qalan dördü isə çökmə idi: proses tutulmamış istisna ilə ölürdü,
    // dispatcher növbəni işləmirdi, nəzarətçi 5–10 saniyə sonra «UI axını cavab vermir»
    // yazırdı. Həmin sətir jurnalın SON sətri olduğu üçün səbəb kimi oxunurdu — əsl səbəb
    // isə başqa faylda idi. Aşağıdakı testlər bu davranışı bir daha mümkünsüz edir.

    /// <summary>
    /// Fatal istisna qeyd olunandan SONRA donma elan edilmir.
    /// </summary>
    [Fact]
    public void A_fatal_fault_silences_the_freeze_report()
    {
        using var f = new Fixture();

        f.Watchdog.NoteFatalFault("Dispatcher.UnhandledException");

        // Proses ölür: UI növbəsi artıq işləmir və vaxt keçir.
        f.Ui.IsFrozen = true;
        f.Advance(TimeSpan.FromSeconds(30));
        f.Watchdog.Probe();

        Assert.True(f.Watchdog.HasStoodDown);
        Assert.False(f.Watchdog.IsFrozen);
        Assert.Empty(f.Events);
    }

    /// <summary>
    /// <b>İKİNCİ QAT.</b> <see cref="MainThreadWatchdog.NoteFatalFault"/> çağırışı wiring-dir
    /// və unudula bilər; dispatcher sağlığı isə strukturdur. Nizamlı bağlanmada növbənin
    /// dayanması NORMALDIR və «donma» kimi yazılmamalıdır.
    /// </summary>
    [Fact]
    public void A_shutting_down_dispatcher_is_not_reported_as_a_freeze()
    {
        using var f = new Fixture();

        f.DispatcherAlive = false;
        f.Ui.IsFrozen = true;
        f.Advance(TimeSpan.FromSeconds(30));
        f.Watchdog.Probe();

        Assert.True(f.Watchdog.HasStoodDown);
        Assert.Empty(f.Events);
    }

    /// <summary>
    /// Susma GERİ QAYITMIR: proses ölərkən növbəyə yığılmış pong-lar gec-gec icra olunsa
    /// belə, nəzarətçi yenidən ölçməyə başlamamalıdır — həmin anda ölçdüyü şey artıq
    /// mənalı deyil.
    /// </summary>
    [Fact]
    public void Standing_down_is_permanent_for_the_rest_of_the_process()
    {
        using var f = new Fixture();

        f.Watchdog.NoteFatalFault("AppDomain.UnhandledException");
        f.DispatcherAlive = true;      // «bərpa» təqlidi
        f.Ui.IsFrozen = true;
        f.Advance(TimeSpan.FromSeconds(60));
        f.Watchdog.Probe();

        Assert.True(f.Watchdog.HasStoodDown);
        Assert.Empty(f.Events);
    }

    /// <summary>Təkrar çağırış təhlükəsizdir — fatal yolda heç nə sınmamalıdır.</summary>
    [Fact]
    public void NoteFatalFault_is_idempotent()
    {
        using var f = new Fixture();

        f.Watchdog.NoteFatalFault("bir");
        f.Watchdog.NoteFatalFault("iki");
        f.Watchdog.NoteFatalFault("üç");

        Assert.True(f.Watchdog.HasStoodDown);
    }

    /// <summary>
    /// SAĞLAM haldan heç nə oğurlanmır: fatal qeyd YOXDURSA və dispatcher işləyirsə,
    /// həqiqi donma ƏVVƏLKİ KİMİ aşkarlanır. Bu test olmasa «susdurma» düzəlişi
    /// nəzarətçini tamamilə kar edə bilərdi və heç kim bunu görməzdi.
    /// </summary>
    [Fact]
    public void A_real_freeze_is_still_detected_after_the_fix()
    {
        using var f = new Fixture();

        f.Ui.IsFrozen = true;
        f.Advance(MainThreadWatchdog.FreezeThreshold + TimeSpan.FromSeconds(1));
        f.Watchdog.Probe();

        Assert.True(f.Watchdog.IsFrozen);
        Assert.False(f.Watchdog.HasStoodDown);
        Assert.Single(f.Events);
        Assert.False(f.Events[0].Recovered);
    }
}

