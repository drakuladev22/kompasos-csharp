using System;
using System.Windows;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// TƏK tarix soruşan modal — sənəd bitmə tarixi, təyinat günü və s. üçün.
///
/// <para>
/// <b>Nə sınmışdı:</b> «İşçi sənədləri» ekranında sənəd əlavə edərkən kod
/// <c>expiryDate: null</c> YAZIRDI — yəni müddət heç cür daxil edilə bilmirdi, nə əlavə
/// edərkən, nə sonra. Müddət isə bu ekranın ƏSAS məqsədidir: bitən sənəd xəbərdarlığı
/// (<c>ListExpiringAsync</c>, 14 gün) məhz ona baxır. Boş müddətlə hər sətir «müddətsiz»
/// sayılırdı və xəbərdarlıq siyahısı HƏMİŞƏ boş qalırdı.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="DateRangeInputWindow"/> yaramır:</b> o, İKİ tarix tələb edir və
/// «bitmə ≥ başlanğıc» yoxlamasını dialoqun içində aparır. Tək tarix üçün onu işlətsəydik,
/// istifadəçi mənasız «başlanğıc» sahəsini də doldurmalı olardı.
/// </para>
///
/// <para>
/// <b>«Müddətsiz» niyə ayrıca qutucuqdur:</b> boş <c>DatePicker</c> iki fərqli niyyəti
/// eyni dəyərə (null) yığırdı — «hələ seçməmişəm» və «bu sənədin müddəti yoxdur».
/// Birincidə düymə bağlı olmalıdır, ikincidə açıq. Qutucuq bu iki halı ayırır.
/// </para>
///
/// <para>
/// <b>Keçmiş tarix bloklanmır.</b> Artıq müddəti bitmiş sənədi sistemə salmaq real haldır
/// (köhnə kadr sənədlərinin rəqəmsallaşdırılması) və onu kəsmək həmin işi mümkünsüz edərdi.
/// Bitmiş sənəd onsuz da hesabatda «Bitib» kimi görünür.
/// </para>
/// </summary>
public partial class DateInputWindow : Window
{
    /// <summary>
    /// Dialoqun nəticəsi. <c>null</c> QAYTARILMASI ləğvi bildirir; <see cref="Date"/>-in
    /// <c>null</c> olması isə «müddətsiz» seçimidir — iki hal qarışmasın deyə ayrı tiplər.
    /// </summary>
    public sealed record DateChoice(DateOnly? Date);

    private readonly bool _allowNoDate;

    /// <summary>Seçilmiş nəticə; ləğv edilibsə <c>null</c>.</summary>
    public DateChoice? Choice { get; private set; }

    private DateInputWindow(
        string title, string message, string fieldLabel, DateOnly? initial, bool allowNoDate)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        FieldLabel.Text = fieldLabel;
        _allowNoDate = allowNoDate;

        if (!allowNoDate) NoDateCheck.Visibility = Visibility.Collapsed;

        if (initial is DateOnly d)
        {
            Picker.SelectedDate = d.ToDateTime(TimeOnly.MinValue);
        }
        else if (allowNoDate)
        {
            // Mövcud sətirdə müddət yoxdursa dialoq onu OLDUĞU kimi göstərir — əks halda
            // «dəyişmə» niyyəti ilə açan istifadəçi səhvən tarix təyin edərdi.
            NoDateCheck.IsChecked = true;
        }

        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
        Validate();
    }


    private void Date_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // Tarix seçmək «müddətsiz»i avtomatik söndürür: ikisi bir-birini istisna edir və
        // istifadəçini «əvvəlcə qutucuğu aç» addımına məcbur etmək mənasız sürtünmədir.
        if (Picker?.SelectedDate is not null && NoDateCheck?.IsChecked == true)
            NoDateCheck.IsChecked = false;
        Validate();
    }

    private void NoDate_Changed(object sender, RoutedEventArgs e) => Validate();

    /// <summary>
    /// Təsdiq düyməsini yalnız aydın niyyət olduqda açır: ya tarix seçilib, ya «müddətsiz».
    /// </summary>
    private void Validate()
    {
        // XAML hadisələri elementlər hazır olmadan atəşlənə bilir.
        if (Picker is null || OkButton is null || NoDateCheck is null) return;

        ErrorText.Visibility = Visibility.Collapsed;
        var noDate = _allowNoDate && NoDateCheck.IsChecked == true;
        Picker.IsEnabled = !noDate;
        OkButton.IsEnabled = noDate || Picker.SelectedDate is not null;

        if (!OkButton.IsEnabled)
        {
            ErrorText.Text = _allowNoDate
                ? "Tarix seçin və ya «Müddətsiz» qutucuğunu işarələyin."
                : "Tarix seçin.";
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_allowNoDate && NoDateCheck.IsChecked == true)
        {
            Choice = new DateChoice(null);
        }
        else
        {
            if (Picker.SelectedDate is not DateTime picked) return;
            Choice = new DateChoice(DateOnly.FromDateTime(picked));
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>
    /// Modal göstərir; ləğv edilərsə <c>null</c>, «müddətsiz» seçilərsə
    /// <c>DateChoice(null)</c> qaytarır.
    /// </summary>
    /// <param name="allowNoDate">
    /// Məcburi tarix soruşulan yerlərdə (məs. konkret təyinat günü) <c>false</c> verilir —
    /// «müddətsiz» qutucuğu ümumiyyətlə görünmür.
    /// </param>
    public static DateChoice? Prompt(
        string title, string message, string fieldLabel = "Tarix",
        DateOnly? initial = null, bool allowNoDate = true)
    {
        var win = new DateInputWindow(title, message, fieldLabel, initial, allowNoDate);
        return win.ShowDialog() == true ? win.Choice : null;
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
