using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>
/// #31 — göndəriş anında DEŞİFRƏ olunmuş SMTP kredensialları.
///
/// <para>
/// <b>Niyə <c>ISmtpSettingsSource</c>-dan AYRI port:</b> Core-dakı port ekranın portudur və
/// parolu QAYTARMIR (o, ViewModel-ə çatsaydı görüntü ağacına və diaqnostikaya sızardı).
/// Bu port isə yalnız Infrastructure daxilindədir və yalnız göndəricinin özü çağırır —
/// yəni açıq parol heç vaxt qat sərhədini keçmir. Eyni ayrılma Telegram üçün də var
/// (<see cref="Integrations.ITelegramCredentialsSource"/>).
/// </para>
/// </summary>
public interface ISmtpCredentialsSource
{
    /// <summary>Tenant-in göndəriş kredensialları. Sətir yoxdursa <c>null</c>.</summary>
    Task<SmtpSendCredentials?> GetSendCredentialsAsync(
        TenantScope tenantScope, CancellationToken ct = default);
}

/// <summary>
/// Deşifrə olunmuş SMTP kredensialları. <b>LOG-A YAZILMIR</b> — <see cref="ToString"/>
/// qəsdən override olunub ki, record-un standart printeri parolu jurnala tökməsin.
/// </summary>
public sealed record SmtpSendCredentials(
    string Host, int Port, bool UseStartTls,
    string FromAddress, string? FromName,
    string? Username, string? Password, bool IsActive)
{
    public bool IsComplete =>
        IsActive
        && !string.IsNullOrWhiteSpace(Host)
        && Port is > 0 and <= 65535
        && !string.IsNullOrWhiteSpace(FromAddress);

    public override string ToString() =>
        $"SmtpSendCredentials {{ Host = {Host}, Port = {Port}, UseStartTls = {UseStartTls}, "
        + $"FromAddress = {FromAddress}, Username = {(string.IsNullOrEmpty(Username) ? "—" : "<var>")}, "
        + $"Password = <gizli>, IsActive = {IsActive} }}";
}
