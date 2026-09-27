using System;
using System.Collections.Specialized;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.Services;

namespace KompasOS.UI.Views.Support;

/// <summary>
/// Sağ-aşağı söhbət pəncərəsinin içindəki view-ların ömür qoşqusu.
///
/// <para>
/// <b>Niyə lazımdır:</b> bu view-lar DI-dan deyil, <c>DataTemplate</c>-dən yaranır —
/// ViewModel <c>DataContext</c> ilə gəlir. Poll taymerini saxlayan ViewModel view ağacdan
/// çıxanda <see cref="IDisposable.Dispose"/> almalıdır (dayandırılmayan arxa-fon döngəsi —
/// bax <c>InterBranchChatView</c> şərhi). <c>ContentPresenter</c> eyni tipli yeni ViewModel
/// gələndə şablonu YENİDƏN İSTİFADƏ edir və <c>Unloaded</c> atəşlənmir — ona görə köhnə
/// <c>DataContext</c> da dəyişiklik anında bağlanır, yenisi isə yüklənir.
/// </para>
///
/// <para>
/// Mesaj siyahısı dəyişəndə aşağıya sürüşdürülür — söhbətdə ən yeni mesaj həmişə görünməlidir.
/// </para>
/// </summary>
internal static class ChatViewLifetime
{
    public static void Attach<TViewModel>(FrameworkElement view, Func<TViewModel, Task> load)
        where TViewModel : class, IDisposable
    {
        view.LoadWhenAttached(() => view.DataContext is TViewModel vm ? load(vm) : Task.CompletedTask);
        view.Unloaded += (_, _) => (view.DataContext as IDisposable)?.Dispose();
        view.DataContextChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OldValue, e.NewValue)) return;
            (e.OldValue as IDisposable)?.Dispose();
            if (view.IsLoaded && e.NewValue is TViewModel vm) _ = load(vm);
        };
    }

    /// <summary>Kolleksiyaya element əlavə olunanda <paramref name="scroll"/>-u sona sürüşdürür.</summary>
    public static void ScrollToEndOnAdd(ItemsControl items, ScrollViewer scroll)
    {
        ((INotifyCollectionChanged)items.Items).CollectionChanged += (_, e) =>
        {
            if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
                scroll.Dispatcher.InvokeAsync(scroll.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
        };
    }
}
