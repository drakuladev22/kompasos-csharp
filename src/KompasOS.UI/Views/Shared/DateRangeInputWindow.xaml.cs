using System;
using System.Windows;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Tarix ARALIĞI soruşan modal — illik məzuniyyət sorğusu üçün.
///
/// <para>
/// <b>Niyə ayrıca sinif:</b> <see cref="ReasonInputWindow"/> sərbəst MƏTN,
/// <see cref="ChoiceInputWindow"/> isə siyahıdan SEÇİM alır. Məzuniyyət sorğusu isə iki
/// tarix tələb edir və aralarındakı əlaqə (bitmə ≥ başlanğıc) elə DİALOQDA yoxlanmalıdır —
/// istifadəçi «göndər» basıb sonra rədd cavabı almamalıdır.
/// </para>
///
/// <para>
/// <b>Keçmiş tarix bloklanmır.</b> Xəstəlik və ya təcili hal sonradan rəsmiləşdirilə bilər;
/// belə sorğunun qəbul edilib-edilməməsi HR-ın qərarıdır, dialoqun deyil. Dialoq yalnız
/// öz-özünə ziddiyyətli aralığı (bitmə &lt; başlanğıc) kəsir.
/// </para>
/// </summary>
public partial class DateRangeInputWindow : Window
{
    /// <summary>Seçilmiş aralıq; ləğv edilibsə <c>null</c>.</summary>
    public (DateOnly Start, DateOnly End)? Range { get; private set; }

    private DateRangeInputWindow(string title, string message)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;

        // Defolt: sabahdan başlayan bir günlük sorğu — ən çox rast gəlinən hal.
        var tomorrow = DateTime.Today.AddDays(1);
        StartPicker.SelectedDate = tomorrow;
        EndPicker.SelectedDate = tomorrow;

        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
        Validate();
    }


    private void Dates_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => Validate();

    /// <summary>
    /// Aralığı yoxlayır və gün sayını göstərir. Səhv hal «göndər» düyməsini bağlayır —
    /// istifadəçi səbəbi DƏRHAL görür.
    /// </summary>
    private void Validate()
    {
        // `Validate` konstruktorda `InitializeComponent`-dən sonra da çağırılır; XAML
        // hadisələri isə elementlər hazır olmadan atəşlənə bilir.
        if (StartPicker is null || EndPicker is null || OkButton is null) return;

        ErrorText.Visibility = Visibility.Collapsed;
        SummaryText.Text = "";
        OkButton.IsEnabled = false;

        if (StartPicker.SelectedDate is not DateTime start || EndPicker.SelectedDate is not DateTime end)
        {
            SummaryText.Text = "Hər iki tarixi seçin.";
            return;
        }

        if (end.Date < start.Date)
        {
            ErrorText.Text = "Bitmə tarixi başlanğıcdan əvvəl ola bilməz.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var days = (end.Date - start.Date).Days + 1;
        SummaryText.Text = $"Seçilmiş müddət: {days} gün.";
        OkButton.IsEnabled = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (StartPicker.SelectedDate is not DateTime start || EndPicker.SelectedDate is not DateTime end) return;
        Range = (DateOnly.FromDateTime(start), DateOnly.FromDateTime(end));
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Modal göstərir; ləğv edilərsə <c>null</c> qaytarır.</summary>
    public static (DateOnly Start, DateOnly End)? Prompt(string title, string message)
    {
        var win = new DateRangeInputWindow(title, message);
        return win.ShowDialog() == true ? win.Range : null;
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
