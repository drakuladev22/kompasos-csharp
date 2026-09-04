using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Notifications;

// ═══════════════════════════════════════════════════════════════════════════
// FAZA 6 / Y-38 — ƏMƏLİYYAT BİLDİRİŞLƏRİ ARTIQ GÖNDƏRİLİR
// ───────────────────────────────────────────────────────────────────────────
// NƏ SINMIŞDI: üç notifier (`LogOvertimeNotifier`, `LogReminderSender`,
// `LogDigestNotifier`) YALNIZ log yazırdı. Fayl başlığı bunu «ETAP» adlandırırdı,
// lakin nəticə budur: fasilə normasının aşılması, ödəniş xatırlatması və icra
// xülasəsi HEÇ KİMƏ çatmırdı. Sahibkar «bildiriş gəlmir» deyəndə cavab «log-a
// baxın» olardı — yəni funksiya faktiki olaraq yoxdur.
//
// NİYƏ DEKORATOR (əvəzləmə deyil): faylın öz şərhi doğru prinsipi qoyub —
// «notifikasiya audit-siz qeyd edilməz» (SPEC bölmə 8). Log sətri AUDİT İZİDİR
// və qalmalıdır; dekorator onun ARDINA real göndərişi əlavə edir. Əvəzləsəydik,
// Telegram söndürülmüş tenant-da hadisə HEÇ YERDƏ qalmazdı.
//
// NİYƏ TELEGRAM: məhsulun mövcud və işlək kanalı budur (`kompasos.telegram_config`,
// per-tenant şifrəli token). SMTP əlavə etmək yeni sirr saxlama, yeni port və yeni
// çatdırılma problemi gətirərdi — halbuki mövcud kanal artıq bu tenant üçün
// konfiqurasiya olunub.
//
// GÖNDƏRİŞ UĞURSUZLUĞU ÇAĞIRANI SINDIRMIR: bildiriş əlavə kanaldır, əməliyyatın
// özü deyil. Overtime hesabatı Telegram çökdüyü üçün dayanmamalıdır — lakin
// uğursuzluq SÜKUTLA da keçmir, WARNING kimi jurnala düşür.
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>Y-38 — dekoratorların ortaq göndəriş məntiqi.</summary>
internal static class TelegramDelivery
{
    /// <summary>
    /// Mesajı göndərir; uğursuzluğu UDMUR, lakin çağırana da ötürmür.
    /// <para>
    /// <c>ITelegramSupportBot.SendAsync</c> uğursuzluqda <c>null</c> qaytarır və səbəbi
    /// özü loglayır (bax <c>TelegramSupportBot</c>: «SƏSSİZ UĞURSUZLUQ YOXDUR»).
    /// Burada yalnız bildiriş kontekstini əlavə edirik ki, jurnalda hansı hadisənin
    /// çatmadığı görünsün.
    /// </para>
    /// </summary>
    public static async Task TrySendAsync(
        ITelegramSupportBot bot, ILogger log, string kind, string text,
        DateTimeOffset serverTime, CancellationToken ct)
    {
        try
        {
            var messageId = await bot
                .SendAsync(text, storeName: "—", employeeName: "—", position: kind, serverTime, ct)
                .ConfigureAwait(false);

            if (messageId is null)
                log.LogWarning("OPS_NOTIFY_NOT_DELIVERED kind={Kind}", kind);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "OPS_NOTIFY_FAILED kind={Kind}", kind);
        }
    }
}

/// <summary>
/// Y-38 — iş vaxtı norması pozuntusunun REAL çatdırılması.
/// Log sətri <see cref="LogOvertimeNotifier"/>-də qalır (audit izi), bu dekorator
/// onun ardına göndərişi əlavə edir.
/// </summary>
public sealed class TelegramOvertimeNotifier : IOvertimeNotifier
{
    private readonly IOvertimeNotifier _inner;
    private readonly ITelegramSupportBot _bot;
    private readonly IServerClock _clock;
    private readonly ILogger<TelegramOvertimeNotifier> _log;

    public TelegramOvertimeNotifier(
        IOvertimeNotifier inner, ITelegramSupportBot bot,
        IServerClock clock, ILogger<TelegramOvertimeNotifier> log)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _bot = bot ?? throw new ArgumentNullException(nameof(bot));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task NotifyOvertimeExceededAsync(
        Guid tenantId, Guid storeId, DateOnly workDate,
        int employeeCount, decimal totalHours, CancellationToken ct = default)
    {
        // Audit izi ƏVVƏLdir: göndəriş sınsa belə hadisə jurnalda qalmalıdır.
        await _inner.NotifyOvertimeExceededAsync(tenantId, storeId, workDate, employeeCount, totalHours, ct)
            .ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var text =
            $"⏱ İş vaxtı norması aşıldı\n" +
            $"Tarix: {workDate:dd.MM.yyyy}\n" +
            $"İşçi sayı: {employeeCount}\n" +
            $"Cəmi saat: {totalHours:0.##}";

        await TelegramDelivery.TrySendAsync(_bot, _log, "overtime", text, now, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Y-38 — ödəniş xatırlatmasının REAL çatdırılması.
/// <para>
/// <b>Diqqət:</b> mesaja e-poçt ünvanı DAXİL EDİLMİR. Ünvan şəxsi məlumatdır və
/// Telegram qrupu ondan geniş auditoriyadır; kimə göndərildiyi
/// <c>payment_reminders_log</c> və audit izində qalır.
/// </para>
/// </summary>
public sealed class TelegramReminderSender : IReminderSender
{
    private readonly IReminderSender _inner;
    private readonly ITelegramSupportBot _bot;
    private readonly IServerClock _clock;
    private readonly ILogger<TelegramReminderSender> _log;

    public TelegramReminderSender(
        IReminderSender inner, ITelegramSupportBot bot,
        IServerClock clock, ILogger<TelegramReminderSender> log)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _bot = bot ?? throw new ArgumentNullException(nameof(bot));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task SendAsync(ReminderMessage message, CancellationToken ct = default)
    {
        await _inner.SendAsync(message, ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var text =
            $"💳 {message.TitleAz}\n" +
            $"Şirkət: {message.TenantName}\n" +
            $"Qalan gün: {message.OffsetDays}";

        await TelegramDelivery.TrySendAsync(_bot, _log, "payment_reminder", text, now, ct).ConfigureAwait(false);
    }
}

/// <summary>Y-38 — icra xülasəsinin REAL çatdırılması.</summary>
public sealed class TelegramDigestNotifier : IDigestNotifier
{
    /// <summary>
    /// Telegram mesajının praktik hədd — bir mesaja bu qədər sətir yığılır.
    /// Xülasə uzun olsa da bir mesajda getməlidir: sətir-sətir göndərmək qrupu
    /// doldurar və oxunuşu pozar.
    /// </summary>
    public const int MaxLinesPerMessage = 40;

    private readonly IDigestNotifier _inner;
    private readonly ITelegramSupportBot _bot;
    private readonly IServerClock _clock;
    private readonly ILogger<TelegramDigestNotifier> _log;

    public TelegramDigestNotifier(
        IDigestNotifier inner, ITelegramSupportBot bot,
        IServerClock clock, ILogger<TelegramDigestNotifier> log)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _bot = bot ?? throw new ArgumentNullException(nameof(bot));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task DeliverAsync(
        Guid tenantId, ExecutiveDigestConfig config,
        DateOnly periodStart, DateOnly periodEnd,
        IReadOnlyList<string> lines, CancellationToken ct = default)
    {
        await _inner.DeliverAsync(tenantId, config, periodStart, periodEnd, lines, ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var text = BuildText(config, periodStart, periodEnd, lines);

        await TelegramDelivery.TrySendAsync(_bot, _log, "executive_digest", text, now, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Mesaj mətni. <c>internal</c>-dır ki, test kəsilmə davranışını canlı Telegram
    /// olmadan yoxlaya bilsin.
    /// </summary>
    internal static string BuildText(
        ExecutiveDigestConfig config, DateOnly periodStart, DateOnly periodEnd, IReadOnlyList<string> lines)
    {
        var header = $"📊 İcra Xülasəsi ({periodStart:dd.MM.yyyy}–{periodEnd:dd.MM.yyyy})\n" +
                     $"Alıcı: {config.RecipientRole}\n";

        if (lines.Count == 0) return header + "\nBu dövr üçün göstərici yoxdur.";

        var shown = Math.Min(lines.Count, MaxLinesPerMessage);
        var body = string.Join("\n", lines.Take(shown));

        // Kəsilmə SÜKUTLA baş vermir — oxuyan neçə sətrin göstərilmədiyini bilir.
        var truncated = lines.Count > shown
            ? $"\n… və daha {lines.Count - shown} sətir (tam versiya proqramdadır)."
            : string.Empty;

        return header + "\n" + body + truncated;
    }
}
