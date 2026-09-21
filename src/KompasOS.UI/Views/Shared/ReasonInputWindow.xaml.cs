using System.Windows;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Səbəb tələb edən qərarlar üçün (məsələn, cərimə rəddi — <c>Fine.MinReversalReasonLength</c>)
/// kiçik modal dialoq. Layihədə hələ <c>MaterialDesignThemes.DialogHost</c> istifadə olunmur —
/// mövcud konvensiya (<c>MessageBox.Show</c>) ilə eyni sadəlikdə saxlanılıb.
///
/// <para>
/// <b>Y-56 — başlıq və hint artıq sabit deyil.</b> Pəncərə <c>WindowStyle="None"</c>-dur,
/// yəni <see cref="Window.Title"/> HEÇ VAXT ekranda görünmür. Çağıranların verdiyi başlıq
/// məhz oraya yazılırdı; ekranda isə hardcode «Səbəb daxil edin» qalırdı. Modal
/// layihədə <b>29 yerdə</b> işlədilir — PIN sıfırlama, şifrə sıfırlama, vəzifə kodu, sənəd
/// nömrəsi, sync konflikti — və hamısı eyni yanlış başlıq + eyni «Səbəb» hinti ilə açılırdı.
/// İndi hər ikisi çağırandan gəlir.
/// </para>
///
/// <para>
/// <b>Bu pəncərə SİRR ÜÇÜN DEYİL.</b> Mətn maskasız <c>TextBox</c>-dadır. PIN, şifrə və
/// digər kredensiallar üçün <see cref="SecretInputWindow"/> işlədilməlidir — o, maskalı
/// <c>PasswordBox</c> işlədir və domen siyasətini (<c>PinPolicy</c>/<c>PasswordPolicy</c>)
/// tətbiq edir.
/// </para>
/// </summary>
public partial class ReasonInputWindow : Window
{
    /// <summary>Səbəb sahəsinin defolt hinti — çağıran başqa mətn verə bilər.</summary>
    public const string DefaultHint = "Səbəb";

    private readonly int _minLength;

    public string? Reason { get; private set; }

    public ReasonInputWindow(
        string title, string message, int minLength,
        string hint = DefaultHint, bool multiline = true)
    {
        InitializeComponent();

        // `Window.Title` görünmür (WindowStyle=None), amma Alt+Tab / avtomatlaşdırma
        // ağacı üçün doğru qalmalıdır — ona görə HƏR İKİSİ yazılır.
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        MessageText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;

        HintAssist.SetHint(ReasonBox, hint);
        ReasonBox.AcceptsReturn = multiline;
        ReasonBox.Height = multiline ? 80 : double.NaN;

        _minLength = minLength;
        if (minLength > 0)
        {
            HelperText.Text = $"Minimum {minLength} simvol.";
            HelperText.Visibility = Visibility.Visible;
        }

        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }


    private void ReasonBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => OkButton.IsEnabled = ReasonBox.Text.Trim().Length >= _minLength;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Reason = ReasonBox.Text.Trim();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Modal göstərir; ləğv edilərsə <c>null</c> qaytarır.</summary>
    /// <param name="title">Ekranda GÖRÜNƏN başlıq (Y-56).</param>
    /// <param name="message">İzah mətni; boşdursa sətir gizlənir.</param>
    /// <param name="minLength">Qəbul üçün minimum simvol sayı.</param>
    /// <param name="hint">Sahə hinti — səbəb OLMAYAN girişlərdə mütləq verilməlidir.</param>
    /// <param name="multiline">Uzun izah üçün <c>true</c>; qısa kod/nömrə üçün <c>false</c>.</param>
    public static string? Prompt(
        string title, string message, int minLength,
        string hint = DefaultHint, bool multiline = true)
    {
        var win = new ReasonInputWindow(title, message, minLength, hint, multiline);
        return win.ShowDialog() == true ? win.Reason : null;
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
