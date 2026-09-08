using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>
/// #31 — <see cref="ISmtpTestSender"/>-in real implementasiyası.
///
/// <para>
/// Göndəriş yolu xatırlatma ilə EYNİ-dir (<see cref="SmtpMailer"/>) — ayrı yol olsaydı
/// test keçər, real göndəriş isə fərqli parametrlə sına bilərdi.
/// </para>
/// </summary>
public sealed class SmtpTestSender : ISmtpTestSender
{
    private readonly ISmtpCredentialsSource _credentials;
    private readonly ISystemLimits _limits;
    private readonly IServerClock _clock;
    private readonly ILogger<SmtpTestSender> _log;

    public SmtpTestSender(
        ISmtpCredentialsSource credentials, ISystemLimits limits,
        IServerClock clock, ILogger<SmtpTestSender> log)
    {
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task SendTestAsync(
        TenantScope tenantScope, string toAddress, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(toAddress))
            throw new InvalidOperationException("Test ünvanı boş ola bilməz.");

        var credentials = await _credentials
            .GetSendCredentialsAsync(tenantScope, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "SMTP quraşdırması tapılmadı — əvvəlcə ayarları yadda saxlayın.");

        // Aktivlik yoxlanılır, çünki söndürülmüş kanalla test etmək operatoru
        // «işləyir» qənaətinə gətirər, real xatırlatma isə getməzdi.
        if (!credentials.IsComplete)
            throw new InvalidOperationException(
                "SMTP quraşdırması natamamdır və ya söndürülüb — test göndərilmədi.");

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var timeout = await SmtpMailer.ResolveTimeoutAsync(_limits, ct).ConfigureAwait(false);

        await SmtpMailer.SendAsync(
            credentials, toAddress,
            subject: "KompasOS — SMTP test məktubu",
            body:
                "Bu, KompasOS-un e-poçt quraşdırmasını yoxlamaq üçün göndərdiyi test məktubudur." +
                Environment.NewLine + Environment.NewLine +
                $"Server: {credentials.Host}:{credentials.Port}" + Environment.NewLine +
                $"Göndərilmə vaxtı (UTC): {now.UtcDateTime:yyyy-MM-dd HH:mm}" + Environment.NewLine +
                Environment.NewLine +
                "Bu məktubu aldınızsa, ödəniş xatırlatmaları da müştərilərə çatacaq.",
            timeout, ct).ConfigureAwait(false);

        // Ünvan JURNALA YAZILMIR (Y-38 qaydası) — yalnız hansı serverə çıxdığımız.
        _log.LogInformation("SMTP_TEST_SENT host={Host} port={Port}", credentials.Host, credentials.Port);
    }
}
