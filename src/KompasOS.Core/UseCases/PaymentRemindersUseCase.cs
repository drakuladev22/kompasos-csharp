using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Reminders;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 8 — ödəniş xatırlatmaları (Python <c>payment_reminders.py</c> köçürməsi).
/// <para>
/// <b>NİYƏ İCAZƏ YOXLAMASI YOXDUR:</b> planlayıcı çağırır, aktor deyil. Master Lisenziya Paneli
/// bütün müştəriləri bir siyahıda görür (per-tenant kontekstdən kənarda) — yeganə çağıran nöqtəsi
/// planlaşdırılmış işdir (bax Python modul başlığı, «run gündə bir dəfə»).
/// </para>
/// <para>
/// <b>QISMƏN UĞURSUZLUĞA DÖZÜMLÜLÜK:</b> bir müştəriyə göndərmə uğursuz olarsa QALANLARI DAVAM EDİR.
/// Uğursuz olan mərhələ <see cref="ISentReminderLog.MarkSentAsync"/> ALMIR — növbəti dövrdə
/// yenidən cəhd edilir.
/// </para>
/// </summary>
public sealed class PaymentRemindersUseCase
{
    /// <summary>Xatırlatma cədvəlinin fallback-ı — mənfi = ƏVVƏL, müsbət = SONRA (bax Python modul başlığı).</summary>
    public static readonly IReadOnlyList<int> DefaultOffsetDays = new[] { -7, -3, -1, 1, 7 };

    private readonly IReminderSender _sender;
    private readonly ISentReminderLog _log;
    private readonly IReadOnlyList<int> _offsets;

    public PaymentRemindersUseCase(
        IReminderSender sender, ISentReminderLog log,
        IReadOnlyList<int>? offsetDays = null)
    {
        _sender = sender; _log = log;
        _offsets = offsetDays ?? DefaultOffsetDays;
    }

    public async Task<ReminderRun> RunAsync(
        IEnumerable<TenantBilling> tenants, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var run = new ReminderRun();

        foreach (var billing in tenants)
        {
            var message = BuildMessage(billing, today, _offsets);
            if (message is null) continue;

            if (await _log.WasSentAsync(message.StageKey, ct).ConfigureAwait(false))
            {
                run.SkippedAlreadySent++;
                continue;
            }

            try
            {
                await _sender.SendAsync(message, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Bir müştəriyə uğursuz göndəriş digərlərini xəbərsiz qoymamalıdır.
                // Uğursuz mərhələ `mark_sent` almır → növbəti dövrdə yenidən cəhd.
                run.Failed.Add(message.TenantId);
                continue;
            }

            await _log.MarkSentAsync(message.StageKey, now, ct).ConfigureAwait(false);
            run.Sent.Add(message);
        }

        return run;
    }

    /// <summary>Bugün bu müştəriyə xatırlatma düşürmü — <c>null</c> = bugün onun üçün mərhələ yoxdur.</summary>
    public static ReminderMessage? BuildMessage(TenantBilling billing, DateOnly today, IReadOnlyList<int>? offsetDays = null)
    {
        var offsets = offsetDays ?? DefaultOffsetDays;
        var daysLeft = billing.DaysUntilExpiry(today);
        if (daysLeft is null) return null;

        // daysLeft müsbətdirsə bitməyə var; offset isə mənfi işarə ilə yazılıb.
        var offset = -daysLeft.Value;
        var found = false;
        foreach (var o in offsets) if (o == offset) { found = true; break; }
        if (!found) return null;

        var (title, body) = offset < 0
            ? ("Lisenziya müddəti yaxınlaşır",
                $"«{billing.TenantName}» lisenziyasının müddəti {Math.Abs(offset)} gün sonra ({billing.ExpiresOn:dd.MM.yyyy}) bitir. Fasiləsiz iş üçün ödənişi vaxtında tamamlayın.")
            : ("Lisenziya müddəti bitib",
                $"«{billing.TenantName}» lisenziyasının müddəti {offset} gün əvvəl ({billing.ExpiresOn:dd.MM.yyyy}) bitib. Ödəniş edilməzsə giriş məhdudlaşdırılacaq.");

        return new ReminderMessage(billing.TenantId, billing.TenantName, billing.ContactEmail, offset, title, body);
    }
}

public sealed class ReminderRun
{
    public List<ReminderMessage> Sent { get; } = new();
    public int SkippedAlreadySent { get; set; }
    public List<string> Failed { get; } = new();
    public int SentCount => Sent.Count;
}

public interface ISentReminderLog
{
    Task<bool> WasSentAsync(string stageKey, CancellationToken ct = default);
    Task MarkSentAsync(string stageKey, DateTimeOffset sentAt, CancellationToken ct = default);
}

public interface IReminderSender
{
    Task SendAsync(ReminderMessage message, CancellationToken ct = default);
}
