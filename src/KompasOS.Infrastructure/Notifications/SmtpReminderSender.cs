using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>
/// #31 — ödəniş xatırlatmasının MÜŞTƏRİYƏ e-poçtla çatdırılması.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="ReminderMessage.ContactEmail"/> zəncirin başından sonuna
/// qədər daşınırdı, lakin onu OXUYAN heç bir göndərici yox idi. Jurnal və Telegram
/// dekoratorları sahibkarın öz kanallarıdır — müştəri isə heç nə almırdı. Yəni
/// <c>payment_reminders_log</c>-a «göndərildi» yazılırdı və bu, faktla uyğun deyildi.
/// </para>
///
/// <para>
/// <b>Niyə DEKORATOR (əvəzləmə deyil):</b> mövcud zəncirin qaydası qalır — əvvəl audit
/// izi (jurnal), sonra sahibkarın Telegram bildirişi, ƏN SONDA müştəriyə məktub. Sıra
/// vacibdir: SMTP sınsa belə hadisə artıq jurnalda və Telegram-dadır, yəni «heç nə baş
/// vermədi» halı mümkün deyil.
/// </para>
///
/// <para>
/// <b>QURAŞDIRILMAYIB ≠ UĞURSUZ.</b> SMTP sətri yoxdursa (və ya <c>is_active=false</c>),
/// göndərici istisna ATMIR: xatırlatma yenə Telegram/jurnal kanalı ilə çatıb, mərhələ
/// möhürlənə bilər. İstisna atsaydıq, poçtu heç vaxt qurmayan quraşdırmada hər tur bütün
/// müştəriləri «uğursuz» siyahısına salar və Telegram bildirişləri hər gün TƏKRARLANARDI.
/// Səbəb bir dəfə WARNING kimi loglanır — sükut yoxdur.
/// </para>
///
/// <para>
/// <b>QURAŞDIRILIB, LAKİN SINDI = UĞURSUZ.</b> Bu halda istisna YUXARI buraxılır:
/// <see cref="PaymentRemindersUseCase"/> mərhələni «göndərildi» möhürləmir və növbəti
/// turda yenidən cəhd edir. Udsaydıq, müştəri məktubu almadan mərhələ bağlanardı.
/// </para>
/// </summary>
public sealed class SmtpReminderSender : IReminderSender
{
    private readonly IReminderSender _inner;
    private readonly ISmtpCredentialsSource _credentials;
    private readonly IAmbientTenantContext _ambient;
    private readonly ISystemLimits _limits;
    private readonly ILogger<SmtpReminderSender> _log;

    /// <summary>
    /// «Quraşdırılmayıb» xəbərdarlığı BİR DƏFƏ yazılır. Hər müştəri üçün təkrarlansaydı,
    /// 200 müştərili quraşdırmada tək tur jurnalı 200 eyni sətirlə doldurardı və real
    /// xətalar onların arasında itərdi.
    /// </summary>
    private bool _unavailableLogged;

    public SmtpReminderSender(
        IReminderSender inner,
        ISmtpCredentialsSource credentials,
        IAmbientTenantContext ambient,
        ISystemLimits limits,
        ILogger<SmtpReminderSender> log)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task SendAsync(ReminderMessage message, CancellationToken ct = default)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));

        // Audit izi + Telegram ƏVVƏLdir (bax sinif başlığı).
        await _inner.SendAsync(message, ct).ConfigureAwait(false);

        var credentials = await ResolveAsync(ct).ConfigureAwait(false);
        if (credentials is null) return;

        if (string.IsNullOrWhiteSpace(message.ContactEmail))
        {
            // Ünvansız müştəri mənbə sorğusunda süzülür; buraya düşürsə mənbə dəyişib.
            // Bu, uğursuzluq DEYİL (təkrar cəhd nəticəni dəyişməz), lakin görünməlidir.
            _log.LogWarning(
                "REMINDER_EMAIL_NO_ADDRESS tenant={TenantId} stage_key={StageKey}",
                message.TenantId, message.StageKey);
            return;
        }

        var timeout = await SmtpMailer.ResolveTimeoutAsync(_limits, ct).ConfigureAwait(false);
        await SmtpMailer
            .SendAsync(credentials, message.ContactEmail, message.TitleAz, message.BodyAz, timeout, ct)
            .ConfigureAwait(false);

        // E-POÇT ÜNVANI JURNALA YAZILMIR (Y-38 qaydası): «kimə» sualı
        // `payment_reminders_log` və audit izindən cavablanır.
        _log.LogInformation(
            "reminder.email.sent tenant={TenantId} stage_key={StageKey} host={Host}",
            message.TenantId, message.StageKey, credentials.Host);
    }

    /// <summary>
    /// Kredensialları oxuyur; kanal əlçatmazdırsa <c>null</c> qaytarır (istisna atmır).
    /// <see cref="NotSupportedException"/> = miqrasiya tətbiq edilməyib,
    /// <c>null</c> sətir = operator hələ qurmayıb — hər ikisi «kanal yoxdur» deməkdir və
    /// xatırlatma zəncirini dayandırmamalıdır.
    /// </summary>
    private async Task<SmtpSendCredentials?> ResolveAsync(CancellationToken ct)
    {
        var ambient = _ambient.Current;
        if (ambient is null)
        {
            LogUnavailableOnce("no-tenant", _ambient.UnavailableReasonAz);
            return null;
        }

        SmtpSendCredentials? credentials;
        try
        {
            credentials = await _credentials
                .GetSendCredentialsAsync(ambient.Scope, ct)
                .ConfigureAwait(false);
        }
        catch (NotSupportedException ex)
        {
            LogUnavailableOnce("no-table", ex.Message);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            // Parol deşifrə olunmadı və ya bağlantı yoxdur — bu, KONFİQURASİYA xətasıdır,
            // şəbəkə uğursuzluğu deyil. Təkrar cəhd faydasızdır, ona görə zəncir dayanmır.
            LogUnavailableOnce("unreadable", ex.Message);
            return null;
        }

        if (credentials is null)
        {
            LogUnavailableOnce("not-configured", "SMTP sətri yoxdur.");
            return null;
        }

        if (!credentials.IsComplete)
        {
            LogUnavailableOnce("inactive", "SMTP quraşdırması söndürülüb və ya natamamdır.");
            return null;
        }

        return credentials;
    }

    private void LogUnavailableOnce(string reason, string detail)
    {
        if (_unavailableLogged) return;
        _unavailableLogged = true;
        _log.LogWarning(
            "REMINDER_EMAIL_CHANNEL_UNAVAILABLE reason={Reason} detail={Detail} — "
            + "xatırlatmalar yalnız jurnal/Telegram kanalı ilə getdi.",
            reason, detail);
    }
}
