using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace KompasOS.UI.Tests;

/// <summary>
/// WPF <c>Dispatcher</c>-in test qarşılığı: <see cref="Post"/> edilən işlər DƏRHAL
/// işləmir — növbəyə düşür və yalnız sahib thread növbəni «pump» edəndə icra olunur.
///
/// <para>
/// <b>Niyə real Dispatcher deyil:</b> iki fərqli davranışı eyni qoşquda yoxlamaq lazımdır.
/// <list type="number">
/// <item><b>Deadlock (K-09):</b> davam Post olunub, thread isə nəticəni gözləyirsə —
/// növbə heç vaxt işlənmir. Burada bunu «pump etməməklə» modelləşdiririk.</item>
/// <item><b>Çökmə (K-10/K-11):</b> <c>async void</c> metodunun tutulmamış istisnası
/// məhz cari <see cref="SynchronizationContext"/>-ə <see cref="Post"/> olunur — WPF-də
/// oradan <c>DispatcherUnhandledException</c>-a, <c>App.xaml.cs</c>-dəki
/// <c>args.Handled = false</c> səbəbindən isə PROSESİN ÖLÜMÜNƏ gedir. Burada həmin
/// istisna <see cref="Unhandled"/>-ə yığılır və test onu görə bilir.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class DispatcherLikeSynchronizationContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly List<Exception> _unhandled = new();

    /// <summary>WPF-də prosesi öldürəcək istisnalar.</summary>
    public IReadOnlyList<Exception> Unhandled
    {
        get { lock (_unhandled) return _unhandled.ToArray(); }
    }

    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

    /// <summary>Sinxron göndərmə — WPF-də <c>Dispatcher.Invoke</c>; testdə sətir-içi icra.</summary>
    public override void Send(SendOrPostCallback d, object? state) => d(state);

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>
    /// Növbəni verilən müddət ərzində işlədir — fon iş bitirdikcə yeni davamlar əlavə
    /// oluna bildiyi üçün müddət boyu təkrarlanır.
    /// </summary>
    public void Pump(TimeSpan window)
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            var deadline = DateTime.UtcNow + window;
            do
            {
                while (_queue.TryDequeue(out var item))
                {
                    try { item.Callback(item.State); }
                    catch (Exception ex)
                    {
                        // Məhz burada WPF prosesi öldürərdi.
                        lock (_unhandled) _unhandled.Add(ex);
                    }
                }
                Thread.Sleep(5);
            }
            while (DateTime.UtcNow < deadline);
        }
        finally { SetSynchronizationContext(previous); }
    }

    /// <summary>Şərt ödənənə (və ya vaxt bitənə) qədər növbəni işlədir.</summary>
    public bool PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                while (_queue.TryDequeue(out var item))
                {
                    try { item.Callback(item.State); }
                    catch (Exception ex) { lock (_unhandled) _unhandled.Add(ex); }
                }
                if (condition()) return true;
                Thread.Sleep(5);
            }
            return condition();
        }
        finally { SetSynchronizationContext(previous); }
    }

    /// <summary>İlk tutulmamış istisnanı olduğu kimi yenidən atır — test diaqnostikası üçün.</summary>
    public void RethrowFirstUnhandled()
    {
        lock (_unhandled)
        {
            if (_unhandled.Count > 0) ExceptionDispatchInfo.Capture(_unhandled[0]).Throw();
        }
    }
}
