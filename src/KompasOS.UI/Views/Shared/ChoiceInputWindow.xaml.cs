using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Siyahıdan BİR element seçdirən kiçik modal — <see cref="ReasonInputWindow"/>-un seçim variantı.
///
/// <para>
/// <b>Niyə ayrıca sinif:</b> <c>ReasonInputWindow</c> sərbəst MƏTN alır; icazə növü kimi
/// dəyərlər isə KATALOQDAN gəlir və istifadəçi onları əl ilə yaza bilməməlidir — səhv
/// yazılmış ad domendə tanınmayan növ deməkdir və cərimə/limit hesablaması səhv gedərdi.
/// </para>
///
/// <para>
/// <b>Tək variant avtomatik seçilmir:</b> dialoq yenə göstərilir. Kiosk axınında işçi nəyə
/// görə fasiləyə çıxdığını TƏSDİQLƏMƏLİDİR — sükutla seçim onun görmədiyi bir qərarı
/// onun adına verərdi. Çağıran tərəf istəsə bir variantlı halda dialoqu ötürə bilər.
/// </para>
/// </summary>
public partial class ChoiceInputWindow : Window
{
    private readonly IReadOnlyList<ChoiceItem> _items;

    /// <summary>Seçilmiş elementin açarı; ləğv edilibsə <c>null</c>.</summary>
    public object? SelectedKey { get; private set; }

    private ChoiceInputWindow(string title, string message, IReadOnlyList<ChoiceItem> items)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        _items = items;
        ChoiceList.ItemsSource = items.Select(i => i.Label).ToList();
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }


    private void ChoiceList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => OkButton.IsEnabled = ChoiceList.SelectedIndex >= 0;

    /// <summary>İki klik = seç və bağla — kioskda toxunuşla iki toxunuş.</summary>
    private void ChoiceList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ChoiceList.SelectedIndex >= 0) Ok_Click(sender, new RoutedEventArgs());
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var index = ChoiceList.SelectedIndex;
        if (index < 0 || index >= _items.Count) return;
        SelectedKey = _items[index].Key;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Bir seçim elementi: ekranda görünən mətn + çağıranın işlədəcəyi açar.</summary>
    public sealed record ChoiceItem(object Key, string Label);

    /// <summary>
    /// Modal göstərir və seçilmiş açarı qaytarır; ləğv edilərsə <c>default</c>.
    /// </summary>
    /// <param name="allowCancel">Kiosk axınında bəzi seçimlər məcburidir — ləğv düyməsi gizlədilir.</param>
    public static TKey? Prompt<TKey>(
        string title, string message, IReadOnlyList<(TKey Key, string Label)> options, bool allowCancel = true)
    {
        if (options is null || options.Count == 0) return default;

        var items = options.Select(o => new ChoiceItem(o.Key!, o.Label)).ToList();
        var win = new ChoiceInputWindow(title, message, items);
        if (!allowCancel) win.CancelButton.Visibility = Visibility.Collapsed;

        return win.ShowDialog() == true && win.SelectedKey is TKey key ? key : default;
    }

    /// <summary>
    /// Esc dialoqu ləğv edir.
    ///
    /// <para>
    /// <b>Niyə əl ilə yazılır:</b> pəncərə <c>WindowStyle="None"</c>-dur, yəni native «X»
    /// düyməsi yoxdur; kənara klikləyib bağlamaq da götürülüb (pəncərə artıq kart
    /// ölçüsündədir, «kənar» qalmayıb). Esc olmasaydı yeganə çıxış «Ləğv et» düyməsi
    /// olardı — klaviatura ilə işləyən istifadəçi üçün tələ.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <c>IsCancel="True"</c> deyil:</b> o, düymənin <c>Click</c>-ini atəşləyir və
    /// WPF ƏLAVƏ olaraq özü <c>DialogResult</c>-u qoyur. Mövcud <c>Cancel_Click</c>
    /// handler-lərimiz onu onsuz da qoyur — ikinci təyinat artıq bağlanmış pəncərədə
    /// <c>InvalidOperationException</c> atır. Bir yol seçilir, iki yol deyil.
    /// </para>
    /// </summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e is not null && e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            return;
        }
        base.OnPreviewKeyDown(e!);
    }
}
