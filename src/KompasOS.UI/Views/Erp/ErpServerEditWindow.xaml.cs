using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Security;
using KompasOS.UI.ViewModels.Erp;

namespace KompasOS.UI.Views.Erp;

/// <summary>
/// «Yeni server əlavə et» / «Redaktə et» wizard modalı.
/// <para>
/// <b>Şifrə code-behind-də plain-text sahə kimi saxlanmır:</b> istifadəçi PasswordBox-a yazır,
/// «Yadda saxla» anında <c>SecurePassword</c>-dan alınıb dərhal maskaya çevrilir və unutlur.
/// SecretHandle plain-text daşımır — bax <see cref="SecretHandle"/> XML şərhi.
/// </para>
/// </summary>
public partial class ErpServerEditWindow : Window
{
    public ErpServerDraft? Result { get; private set; }

    private ErpServerEditWindow(ErpServer? existing)
    {
        InitializeComponent();
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);

        ConnectorTypeBox.ItemsSource = new[]
        {
            ErpConnectorType.Http,
            ErpConnectorType.Com,
            ErpConnectorType.FileExchange,
        };

        if (existing is not null)
        {
            HeaderText.Text = $"1C serveri redaktə et — «{existing.ServerName}»";
            ServerNameBox.Text = existing.ServerName;
            ConnectorTypeBox.SelectedItem = existing.ConnectorType;
            HostBox.Text = existing.Host;
            PortBox.Text = existing.Port.ToString(CultureInfo.InvariantCulture);
            InfobaseBox.Text = existing.Infobase;
            UsernameBox.Text = existing.Username;
            SyncIntervalBox.Text = existing.SyncIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            HeaderText.Text = "Yeni 1C serveri əlavə et";
            ConnectorTypeBox.SelectedItem = ErpConnectorType.Http;
            PortBox.Text = "8080";
            SyncIntervalBox.Text = "300";
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var name = ServerNameBox.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("Server adı boş ola bilməz.");
            return;
        }
        if (ConnectorTypeBox.SelectedItem is not ErpConnectorType type)
        {
            ShowError("Bağlantı tipi seçilməlidir.");
            return;
        }
        if (!int.TryParse(PortBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            port = 0;
        if (!int.TryParse(SyncIntervalBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sync)
            || sync <= 0)
        {
            ShowError("Sinxronizasiya dövrü müsbət saniyə olmalıdır.");
            return;
        }

        // Y-45 — açıq parol KEÇİCİ olaraq qaytarılır ki, Infrastructure onu şifrələyib
        // `password_encrypted`-ə yaza bilsin. Əvvəl mətn burada atılırdı və sütun HEÇ VAXT
        // doldurulmurdu, yəni 1C-yə autentifikasiya mümkün deyildi.
        //
        // Mətn NƏ aqreqata, NƏ log-a düşür; domendə yalnız maskalı `SecretHandle` qalır
        // (SEC-016). Eyni güzəşt webhook sirri yolunda da qəbul edilib: `SecureString`
        // Npgsql-ə birbaşa verilə bilmir, ona görə şifrələmə anına qədər idarə olunan
        // sətir qaçılmazdır.
        SecretHandle? newPassword = null;
        string? plainPassword = null;
        var secure = PasswordBox.SecurePassword;
        if (secure.Length > 0)
        {
            plainPassword = ToPlain(secure);
            newPassword = MaskOf(plainPassword);
        }

        Result = new ErpServerDraft(
            name, type,
            HostBox.Text?.Trim() ?? string.Empty,
            port,
            InfobaseBox.Text?.Trim() ?? string.Empty,
            UsernameBox.Text?.Trim() ?? string.Empty,
            newPassword,
            sync,
            plainPassword);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// <c>SecureString</c>-dan açıq mətni çıxarır. Ara BSTR bufer <c>finally</c>-də
    /// SIFIRLANIR (<see cref="Marshal.ZeroFreeBSTR"/>) — idarə olunmayan yaddaşda iz qalmır.
    /// </summary>
    private static string ToPlain(SecureString secure)
    {
        IntPtr bstr = IntPtr.Zero;
        try
        {
            bstr = Marshal.SecureStringToBSTR(secure);
            return Marshal.PtrToStringBSTR(bstr) ?? string.Empty;
        }
        finally
        {
            if (bstr != IntPtr.Zero) Marshal.ZeroFreeBSTR(bstr);
        }
    }

    /// <summary>
    /// Domendə saxlanılan MASKA. Son dörd simvol qalır ki, istifadəçi hansı parolu
    /// yazdığını tanısın; qalan hissə görünmür (SEC-016).
    /// </summary>
    private static SecretHandle MaskOf(string plain)
    {
        var suffix = plain.Length <= 4 ? plain : plain[^4..];
        return new SecretHandle(new string('•', 8) + suffix, DateTimeOffset.UtcNow);
    }

    public static ErpServerDraft? Prompt(ErpServer? existing)
    {
        var win = new ErpServerEditWindow(existing);
        return win.ShowDialog() == true ? win.Result : null;
    }
}
