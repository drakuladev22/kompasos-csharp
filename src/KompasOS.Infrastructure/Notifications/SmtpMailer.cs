using System;
using System.Net;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>
/// #31 — SMTP göndərişinin TƏK yeri.
///
/// <para>
/// <b>Niyə ayrıca sinif:</b> iki çağıran var — ödəniş xatırlatması
/// (<see cref="SmtpReminderSender"/>) və ekrandakı «test məktubu» düyməsi
/// (<see cref="SmtpTestSender"/>). Kodu kopyalasaydıq, test məktubu KEÇƏR, real
/// xatırlatma isə fərqli parametrlə (məsələn TLS bayrağı) SINA bilərdi — yəni test
/// düyməsi YALAN təsdiq verərdi. Eyni yol = testin mənası.
/// </para>
///
/// <para>
/// <b>MailKit əvəzinə <see cref="SmtpClient"/>:</b> lazım olan yeganə şey STARTTLS ilə
/// düz mətn məktubudur. Yeni NuGet asılılığı (və onun tranzitiv paketləri) bu qədər dar
/// ehtiyac üçün publish ölçüsünə və təhlükəsizlik yenilənməsi yükünə dəyməz.
/// </para>
/// </summary>
internal static class SmtpMailer
{
    /// <summary>
    /// Fallback taymaut — həqiqi mənbə <c>EMAIL_SMTP_TIMEOUT_SECONDS</c> sistem limitidir.
    /// </summary>
    internal const double FallbackTimeoutSeconds = 15;

    /// <summary>
    /// Taymautun məqbul aralığı. <b>Root parametri deyil, HƏDDDİR:</b> 0 saniyə göndərişi
    /// dərhal öldürərdi, saatlarla gözləmə isə fon işçisini kilidləyərdi — hər ikisi
    /// limitin mənasını itirir, ona görə dəyər bu aralığa sıxılır.
    /// </summary>
    internal const double MinTimeoutSeconds = 3;

    /// <inheritdoc cref="MinTimeoutSeconds"/>
    internal const double MaxTimeoutSeconds = 120;

    /// <summary>
    /// Limitdən taymaut oxuyur; oxunmasa göndəriş DAYANMIR, fallback ilə davam edir.
    /// </summary>
    internal static async Task<double> ResolveTimeoutAsync(ISystemLimits limits, CancellationToken ct)
    {
        double seconds;
        try
        {
            seconds = (double)await limits
                .GetDecimalAsync(TenantScope.Root, SystemLimitKey.EmailSmtpTimeoutSeconds, ct)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            seconds = FallbackTimeoutSeconds;
        }

        if (double.IsNaN(seconds) || seconds <= 0) seconds = FallbackTimeoutSeconds;
        return Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds);
    }

    internal static async Task SendAsync(
        SmtpSendCredentials credentials, string toAddress,
        string subject, string body, double timeoutSeconds, CancellationToken ct)
    {
        using var client = new SmtpClient(credentials.Host, credentials.Port)
        {
            EnableSsl = credentials.UseStartTls,
            Timeout = (int)(timeoutSeconds * 1000),
            DeliveryMethod = SmtpDeliveryMethod.Network,
        };

        if (!string.IsNullOrWhiteSpace(credentials.Username))
        {
            // `UseDefaultCredentials` AÇIQ şəkildə söndürülür: `true` qalsaydı Windows
            // hesabı ilə qoşulma cəhdi edilər və verilən istifadəçi adı NƏZƏRƏ ALINMAZDI.
            client.UseDefaultCredentials = false;
            client.Credentials = new NetworkCredential(
                credentials.Username, credentials.Password ?? string.Empty);
        }

        using var mail = new MailMessage
        {
            From = string.IsNullOrWhiteSpace(credentials.FromName)
                ? new MailAddress(credentials.FromAddress)
                : new MailAddress(credentials.FromAddress, credentials.FromName),
            Subject = subject,
            Body = body,
            // HTML DEYİL: mətn xatırlatmadır. HTML seçsəydik şablon-injection səthi
            // açılardı (müştəri adı mesajın içindədir) və heç bir görüntü faydası olmazdı.
            IsBodyHtml = false,
        };
        mail.To.Add(new MailAddress(toAddress));

        // `SendMailAsync(MailMessage, CancellationToken)` .NET 5+-dədir — planlayıcı
        // dayandırılanda göndəriş asılı qalmır.
        await client.SendMailAsync(mail, ct).ConfigureAwait(false);
    }
}
