using System;
using System.Threading;

namespace KompasOS.UI.Tests;

/// <summary>
/// xUnit MTA thread-pool işlədir; WPF <c>DispatcherObject</c> (SnackbarMessageQueue,
/// UserControl və s.) STA tələb edir. Bu helper test bədənini yeni STA thread-də icra edir
/// və exception-u geri qaytarır. Ayrı NuGet paketinə ehtiyac yoxdur.
/// </summary>
internal static class Sta
{
    public static void Run(Action action)
    {
        Exception? captured = null;
        var t = new Thread(() =>
        {
            try
            {
                // SnackbarMessageQueue və digər WPF komponentləri thread-də Dispatcher tələb edir.
                // Dispatcher.CurrentDispatcher get-i mövcud olmadıqda birini yaradır.
                _ = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                action();
            }
            catch (Exception e) { captured = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (captured is not null) throw captured;
    }

    /// <summary>
    /// Asinxron test bədəni üçün.
    ///
    /// <para>
    /// <b>Niyə sadəcə <c>.GetAwaiter().GetResult()</c> yazmaq olmur:</b> ViewModel-lər
    /// <c>ConfigureAwait(true)</c> işlədir (qəsdən — davamı UI thread-ində olmalıdır).
    /// Bloklasaq davam Dispatcher növbəsinə düşür, növbəni işlədən isə olmur — test
    /// kilidlənir. Ona görə burada həqiqi mesaj dövrəsi işə salınır və <c>Task</c>
    /// bitən kimi dayandırılır.
    /// </para>
    /// </summary>
    public static void Run(Func<System.Threading.Tasks.Task> asyncAction)
    {
        Run(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var frame = new System.Windows.Threading.DispatcherFrame();
            Exception? inner = null;

            _ = dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await asyncAction().ConfigureAwait(true); }
                catch (Exception e) { inner = e; }
                finally { frame.Continue = false; }
            }));

            System.Windows.Threading.Dispatcher.PushFrame(frame);
            if (inner is not null) throw inner;
        });
    }
}
