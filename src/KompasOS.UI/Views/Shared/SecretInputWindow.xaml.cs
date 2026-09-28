using System;
using System.Windows;
using System.Windows.Input;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Maskalı kredensial dialoqu — yeni PIN və yeni müvəqqəti şifrə üçün.
///
/// <para>
/// <b>Y-57 — niyə ayrıca pəncərə.</b> Hər ikisi əvvəl ümumi <see cref="ReasonInputWindow"/>-dan,
/// maskasız <c>TextBox</c>-dan (üstəlik <c>AcceptsReturn="True"</c> ilə) toplanırdı. İki nəticə:
/// (1) HR-in monitorunda işçinin yeni PIN-i/şifrəsi açıq mətnlə dayanırdı;
/// (2) yeganə yoxlama uzunluq idi — «abcd» qanuni PIN sayılırdı, kiosk PIN-pad-ı isə
/// hərf göndərə bilmir, yəni işçi terminala HEÇ VAXT girə bilməzdi.
/// Qaydalar indi domendəndir (<see cref="SecretInputRules"/> → <c>PinPolicy</c>/<c>PasswordPolicy</c>).
/// </para>
///
/// <para>
/// <b>Açıq mətn heç bir ViewModel-də saxlanılmır.</b> Dəyər YALNIZ <c>PasswordBox</c>-da
/// yaşayır, təsdiq anında bir dəfə oxunur (<see cref="TakeSecret"/>) və pəncərə bağlananda
/// hər iki qutu təmizlənir. Bu, <c>EmployeeEditWindow</c>-dakı
/// <c>PinProvider</c>/<c>PasswordProvider</c> deleqat naxışının eyni məntiqi:
/// sirr <see cref="CommunityToolkit.Mvvm.ComponentModel.ObservablePropertyAttribute"/>
/// arxasında da, binding-də də görünmür.
/// </para>
///
/// <para>
/// Sirr NƏ log-a, NƏ audit mətninə, NƏ status sətrinə yazılır — çağıran onu dərhal
/// hash-ləyib atmalıdır.
/// </para>
/// </summary>
public partial class SecretInputWindow : Window
{
    private readonly SecretKind _kind;
    private string? _secret;

    private readonly PinPolicy? _pinPolicy;

    private SecretInputWindow(SecretKind kind, string title, string message, PinPolicy? pinPolicy = null)
    {
        InitializeComponent();
        _kind = kind;
        _pinPolicy = pinPolicy;

        // `Window.Title` görünmür (WindowStyle=None), amma Alt+Tab / avtomatlaşdırma
        // ağacı üçün doğru qalmalıdır.
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        MessageText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;

        PrimaryLabel.Text = SecretInputRules.PrimaryLabel(kind);
        RuleText.Text = SecretInputRules.RuleHint(kind, pinPolicy);

        if (SecretInputRules.IsSingleField(kind))
        {
            ConfirmLabel.Visibility = Visibility.Collapsed;
            ConfirmBox.Visibility = Visibility.Collapsed;
        }

        var max = SecretInputRules.MaxLength(kind, pinPolicy);
        if (max > 0)
        {
            PrimaryBox.MaxLength = max;
            ConfirmBox.MaxLength = max;
        }

        Closed += OnClosed;
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }

    /// <summary>
    /// Sirri BİR DƏFƏ qaytarır və daxili sahəni boşaldır — təsadüfən ikinci dəfə
    /// oxunub başqa yerə yazılması mümkün olmasın.
    /// </summary>
    private string? TakeSecret()
    {
        var value = _secret;
        _secret = null;
        return value;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // Qutular da təmizlənir: pəncərə obyektinin GC-yə düşməsini gözləmirik.
        PrimaryBox.Clear();
        ConfirmBox.Clear();
        Closed -= OnClosed;
    }


    /// <summary>PIN sahəsinə rəqəm OLMAYAN simvol ümumiyyətlə düşmür (yapışdırma daxil).</summary>
    private void Secret_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = !SecretInputRules.IsAcceptableInput(_kind, e.Text);

    /// <summary>
    /// Boşluq <c>PreviewTextInput</c>-a düşmür — ayrıca bloklanır. PIN-də də,
    /// şifrədə də baş/son boşluq siyasətlə qadağandır.
    /// </summary>
    private void Secret_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) e.Handled = true;
    }

    private void Input_Changed(object sender, RoutedEventArgs e)
    {
        var value = PrimaryBox.Password;
        var repeat = ConfirmBox.Password;

        var problem = SecretInputRules.Describe(_kind, value, repeat, _pinPolicy);
        ErrorText.Text = problem ?? string.Empty;
        ErrorText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        OkButton.IsEnabled = SecretInputRules.IsAcceptable(_kind, value, repeat, _pinPolicy);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!SecretInputRules.IsAcceptable(_kind, PrimaryBox.Password, ConfirmBox.Password, _pinPolicy)) return;
        _secret = PrimaryBox.Password;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Yeni kiosk PIN-i soruşur; ləğv edilərsə <c>null</c>.</summary>
    public static string? PromptPin(string title, string message, PinPolicy? policy = null)
        => Prompt(SecretKind.Pin, title, message, policy);

    /// <summary>MÖVCUD PIN-i soruşur (tək sahə); ləğv edilərsə <c>null</c>.</summary>
    public static string? PromptExistingPin(string title, string message)
        => Prompt(SecretKind.PinCheck, title, message);

    /// <summary>Yeni müvəqqəti şifrə soruşur; ləğv edilərsə <c>null</c>.</summary>
    public static string? PromptPassword(string title, string message)
        => Prompt(SecretKind.Password, title, message);

    /// <summary>YENİ ehtiyat nüsxə bərpa şifrəsi (iki sahə); ləğv edilərsə <c>null</c>.</summary>
    public static string? PromptRecoveryPassword(string title, string message)
        => Prompt(SecretKind.RecoveryPassword, title, message);

    /// <summary>MÖVCUD bərpa şifrəsi (tək sahə); ləğv edilərsə <c>null</c>.</summary>
    public static string? PromptExistingRecoveryPassword(string title, string message)
        => Prompt(SecretKind.RecoveryPasswordCheck, title, message);

    private static string? Prompt(SecretKind kind, string title, string message, PinPolicy? policy = null)
    {
        var win = new SecretInputWindow(kind, title, message, policy);
        return win.ShowDialog() == true ? win.TakeSecret() : null;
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
