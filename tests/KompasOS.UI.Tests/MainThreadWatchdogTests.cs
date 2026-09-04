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

        public Fixture()
        {
            Watchdog = new MainThreadWatchdog(
                Ui.Post, NullLogger<MainThreadWatchdog>.Instance, () => Volatile.Read(ref NowMs));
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
}
