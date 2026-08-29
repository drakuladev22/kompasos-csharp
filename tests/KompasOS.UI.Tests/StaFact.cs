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
}
