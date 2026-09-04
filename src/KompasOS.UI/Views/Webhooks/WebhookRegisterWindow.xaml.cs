using System;
using System.Runtime.InteropServices;
using System.Windows;
using KompasOS.UI.ViewModels.Webhooks;

namespace KompasOS.UI.Views.Webhooks;

/// <summary>
/// Yeni webhook (və ya yeni açar) daxil etmə modalı.
/// <para>
/// Açar PasswordBox-un <c>SecurePassword</c>-undan alınır, plain-text kimi property olaraq saxlanmır —
/// dərhal use-case-ə ötürülür.
/// </para>
/// </summary>
public partial class WebhookRegisterWindow : Window
{
    public WebhookDraft? Result { get; private set; }

    private WebhookRegisterWindow(bool regenerating, string? existingEvent, string? existingUrl)
    {
        InitializeComponent();
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);

        HeaderText.Text = regenerating
            ? "Yeni imza açarı — yeni sətir yaradılır"
            : "Yeni webhook qeydiyyatı";
        if (regenerating)
        {
            EventTypeBox.Text = existingEvent ?? string.Empty;
            EventTypeBox.IsReadOnly = true;
            TargetUrlBox.Text = existingUrl ?? string.Empty;
            TargetUrlBox.IsReadOnly = true;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var evt = EventTypeBox.Text?.Trim() ?? string.Empty;
        var url = TargetUrlBox.Text?.Trim() ?? string.Empty;
        if (evt.Length == 0 || url.Length == 0)
        {
            Show("Hadisə tipi və URL boş ola bilməz.");
            return;
        }
        if (SecretBox.SecurePassword.Length < 16)
        {
            Show("İmza açarı minimum 16 simvol olmalıdır.");
            return;
        }

        var secret = ConsumeSecureString();
        if (secret is null)
        {
            Show("Açar oxuna bilmədi.");
            return;
        }
        Result = new WebhookDraft(evt, url, secret);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Show(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private string? ConsumeSecureString()
    {
        IntPtr bstr = IntPtr.Zero;
        try
        {
            bstr = Marshal.SecureStringToBSTR(SecretBox.SecurePassword);
            return Marshal.PtrToStringBSTR(bstr);
        }
        finally
        {
            if (bstr != IntPtr.Zero) Marshal.ZeroFreeBSTR(bstr);
        }
    }

    public static WebhookDraft? Prompt(bool regenerating, string? existingEvent, string? existingUrl)
    {
        var win = new WebhookRegisterWindow(regenerating, existingEvent, existingUrl);
        return win.ShowDialog() == true ? win.Result : null;
    }
}
