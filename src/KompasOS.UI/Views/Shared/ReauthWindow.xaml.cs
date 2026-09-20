using System;
using System.Windows;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// TƏKRAR-AUTENTİFİKASİYA — imtiyazlı əməliyyatdan ƏVVƏL şəxsiyyətin yenidən sübutu.
///
/// <para>
/// <b>Niyə var:</b> vendor Root sessiyasında başlıqdakı «Şirkət» seçicisi istifadəçini
/// BAŞQA şirkətin məlumatına keçirir. Bu, cross-tenant əməliyyatdır — sistemdəki ən
/// imtiyazlı keçiddir. Əvvəl o, tək bir siçan kliki ilə, HEÇ BİR təsdiq olmadan baş
/// verirdi: açıq qalmış Root sessiyası olan maşına fiziki çıxışı olan hər kəs bütün
/// müştərilərin məlumatını bir-bir gəzə bilərdi.
/// </para>
///
/// <para>
/// <b>Niyə istifadəçi adı DA soruşulur, yalnız parol yox:</b> mövcud
/// <c>IPasswordAuthenticator.LoginAsync</c> username əsaslıdır və onu işlətmək iki şey
/// qazandırır — yeni port metodu icad edilmir, və mövcud <b>lockout/throttle</b>
/// mexanizmi təkrar-autentifikasiyaya da tətbiq olunur (brute-force pulsuz deyil).
/// Çağıran tərəf ayrıca yoxlayır ki, təsdiq edən şəxs MƏHZ cari aktordur — əks halda
/// başqa etibarlı hesabla təsdiq vermək mümkün olardı.
/// </para>
///
/// <para>
/// Parol <see cref="System.Windows.Controls.PasswordBox"/>-dadır və heç vaxt bağlanmır
/// (binding onu yaddaşda açıq <c>string</c> kimi saxlayardı). Pəncərə bağlananda dəyər
/// təmizlənir.
/// </para>
/// </summary>
public partial class ReauthWindow : Window
{
    /// <summary>Daxil edilmiş istifadəçi adı — çağıran YOXLAYIR.</summary>
    public string Username { get; private set; } = string.Empty;

    /// <summary>Daxil edilmiş parol — çağıran YOXLAYIR.</summary>
    public string Password { get; private set; } = string.Empty;

    private ReauthWindow(string message)
    {
        InitializeComponent();
        MessageText.Text = message;
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
        Loaded += (_, _) => UsernameBox.Focus();
    }

    /// <summary>
    /// Modal təsdiq pəncərəsi. <c>null</c> = istifadəçi imtina etdi.
    /// </summary>
    public static (string Username, string Password)? Prompt(string message)
    {
        var win = new ReauthWindow(message);
        return win.ShowDialog() == true
            ? (win.Username, win.Password)
            : null;
    }

    /// <summary>Hər iki sahə dolmayınca təsdiq düyməsi bağlıdır.</summary>
    private void Input_Changed(object sender, EventArgs e)
        => OkButton.IsEnabled =
            !string.IsNullOrWhiteSpace(UsernameBox.Text) &&
            PasswordBox.Password.Length > 0;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Username = UsernameBox.Text.Trim();
        Password = PasswordBox.Password;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    protected override void OnClosed(EventArgs e)
    {
        // Parol qutusunu təmizlə — pəncərə obyekti GC-yə qədər yaddaşda qala bilər.
        PasswordBox.Clear();
        base.OnClosed(e);
    }
}
