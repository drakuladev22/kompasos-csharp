using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Şifrə dəyişmə modalı — <see cref="PasswordLoginOutcome.MustChangePassword"/>
/// axınının qapanışı.
/// <para>
/// <b>Niyə var:</b> əvvəl bu axın implement olunmamışdı (LoginViewModel-də TODO) —
/// admin bir işçinin şifrəsini sıfırladıqdan sonra həmin işçi HEÇ VAXT daxil ola
/// bilmirdi: login <c>MustChangePassword</c> qaytarır, UI isə yalnız snackbar
/// göstərib dayanırdı.
/// </para>
/// <para>
/// Dizayn: <c>ReasonInputWindow</c> ilə eyni Liquid Glass modal naxışı —
/// GlassPanel qardaş fon qatı, adlandırılmış uşaqlar Window NameScope-unda.
/// </para>
/// </summary>
public partial class ChangePasswordWindow : Window
{
    private readonly IPasswordAuthenticator _auth;
    private readonly string _username;
    private bool _busy;

    /// <summary>Şifrə uğurla dəyişdirilibsə <c>true</c>.</summary>
    public bool Changed { get; private set; }

    /// <summary>Uğurlu dəyişiklikdən sonra istifadəçinin yeni şifrəsi — dərhal login üçün.</summary>
    public string? NewPassword { get; private set; }

    public ChangePasswordWindow(IPasswordAuthenticator auth, string username, string? subtitle = null)
    {
        InitializeComponent();
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _username = username ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(subtitle))
            SubtitleText.Text = subtitle;

        RefreshPolicy();
        Loaded += (_, _) => CurrentBox.Focus();
    }

    /// <summary>Siyasət sətri — canlı göstərici üçün (ikon + rəng + mətn).</summary>
    private sealed record PolicyRow(string IconKind, Brush Brush, string Text);

    private void NewBox_PasswordChanged(object sender, RoutedEventArgs e) => RefreshPolicy();

    /// <summary>
    /// Yeni şifrəni <see cref="PasswordPolicy"/>-yə görə canlı yoxlayır və
    /// «Şifrəni dəyiş» düyməsini yalnız hər şərt ödənəndə aktivləşdirir.
    /// </summary>
    private void RefreshPolicy()
    {
        var pwd = NewBox.Password;
        var confirm = ConfirmBox.Password;
        var policy = PasswordPolicy.Default;

        // Hər qaydanı ayrıca yoxlamaq üçün: boş sətir bütün qaydaları pozur,
        // ona görə qayda-qayda ayrıca sınayırıq.
        var problems = policy.Validate(pwd);
        var rows = new List<PolicyRow>();

        void Add(string requirement)
        {
            var failed = problems.Contains(requirement);
            rows.Add(new PolicyRow(
                failed ? "CircleOutline" : "CheckCircle",
                failed ? Brushes.Gray : Brushes.MediumSeaGreen,
                requirement));
        }

        Add($"minimum {policy.MinLength} simvol olmalıdır");
        Add("ən azı bir böyük hərf olmalıdır");
        Add("ən azı bir kiçik hərf olmalıdır");
        Add("ən azı bir rəqəm olmalıdır");
        Add("ən azı bir xüsusi simvol olmalıdır");

        var matches = !string.IsNullOrEmpty(pwd) && string.Equals(pwd, confirm, StringComparison.Ordinal);
        rows.Add(new PolicyRow(
            matches ? "CheckCircle" : "CircleOutline",
            matches ? Brushes.MediumSeaGreen : Brushes.Gray,
            "təkrar sahə ilə eyni olmalıdır"));

        PolicyList.ItemsSource = rows;
        SaveButton.IsEnabled = !_busy && problems.Count == 0 && matches;
    }

    private void ConfirmBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SaveButton.IsEnabled)
        {
            e.Handled = true;
            _ = SaveAsync();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => _ = SaveAsync();

    private async Task SaveAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            var result = await _auth.ChangeOwnPasswordAsync(
                _username, CurrentBox.Password, NewBox.Password).ConfigureAwait(true);

            switch (result.Outcome)
            {
                case PasswordChangeOutcome.Success:
                    Changed = true;
                    NewPassword = NewBox.Password;
                    DialogResult = true;
                    Close();
                    return;

                case PasswordChangeOutcome.InvalidCurrentPassword:
                    ShowStatus("Cari şifrə yanlışdır.");
                    CurrentBox.Clear();
                    CurrentBox.Focus();
                    break;

                case PasswordChangeOutcome.WeakPassword:
                    ShowStatus(result.DiagnosticMessage ?? "Şifrə tələblərə cavab vermir.");
                    break;

                case PasswordChangeOutcome.SameAsCurrent:
                    ShowStatus("Yeni şifrə köhnə şifrə ilə eyni ola bilməz.");
                    NewBox.Clear();
                    ConfirmBox.Clear();
                    NewBox.Focus();
                    break;

                case PasswordChangeOutcome.LockedOut:
                    ShowStatus(result.DiagnosticMessage ?? "Hesab müvəqqəti bloklanıb.");
                    break;

                case PasswordChangeOutcome.Deactivated:
                    ShowStatus(result.DiagnosticMessage ?? "Hesab deaktiv edilib.");
                    break;

                default:
                    ShowStatus(result.DiagnosticMessage ?? "Xəta baş verdi.");
                    break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ChangePasswordWindow] {ex}");
            ShowStatus("Gözlənilməz xəta baş verdi. Log-a baxın.");
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CurrentBox.IsEnabled = NewBox.IsEnabled = ConfirmBox.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
        if (busy) SaveButton.IsEnabled = false;
        else RefreshPolicy();
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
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
