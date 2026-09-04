using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-38 — əməliyyat bildirişlərinin REAL çatdırılması.
///
/// <para>
/// <b>Nə sınmışdı:</b> üç notifier YALNIZ log yazırdı. Fasilə normasının aşılması, ödəniş
/// xatırlatması və icra xülasəsi HEÇ KİMƏ çatmırdı — sahibkar «bildiriş gəlmir» deyəndə
/// cavab «log-a baxın» olardı, yəni funksiya faktiki olaraq yox idi.
/// </para>
///
/// <para>
/// <b>Niyə dekorator:</b> log sətri AUDİT İZİDİR (SPEC bölmə 8: «notifikasiya audit-siz
/// qeyd edilməz»). Əvəzləsəydik, Telegram söndürülmüş tenant-da hadisə heç yerdə qalmazdı.
/// </para>
/// </summary>
public class TelegramOpsNotifierTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Store = Guid.NewGuid();

    // ─────────────── çatdırılma ───────────────

    [Fact]
    public async Task Overtime_notification_is_both_logged_and_sent()
    {
        var inner = new RecordingOvertimeNotifier();
        var bot = new RecordingBot();
        var notifier = new TelegramOvertimeNotifier(
            inner, bot, new FixedClock(), NullLogger<TelegramOvertimeNotifier>.Instance);

        await notifier.NotifyOvertimeExceededAsync(Tenant, Store, new DateOnly(2026, 3, 10), 4, 12.5m);

        Assert.Equal(1, inner.Calls);                       // audit izi qalır
        var sent = Assert.Single(bot.Sent);
        Assert.Contains("12,5", sent.Replace('.', ','), StringComparison.Ordinal);
        Assert.Contains("10.03.2026", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reminder_is_both_logged_and_sent()
    {
        var inner = new RecordingReminderSender();
        var bot = new RecordingBot();
        var sender = new TelegramReminderSender(
            inner, bot, new FixedClock(), NullLogger<TelegramReminderSender>.Instance);

        await sender.SendAsync(NewReminder());

        Assert.Equal(1, inner.Calls);
        Assert.Single(bot.Sent);
    }

    /// <summary>
    /// E-poçt ünvanı MESAJA DÜŞMÜR: Telegram qrupu ünvanın aid olduğu auditoriyadan
    /// genişdir. «Kimə göndərildi» sualı audit izindən cavablanır.
    /// </summary>
    [Fact]
    public async Task Reminder_message_never_contains_the_contact_email()
    {
        var bot = new RecordingBot();
        var sender = new TelegramReminderSender(
            new RecordingReminderSender(), bot, new FixedClock(),
            NullLogger<TelegramReminderSender>.Instance);

        await sender.SendAsync(NewReminder());

        Assert.DoesNotContain("@", Assert.Single(bot.Sent), StringComparison.Ordinal);
    }

    // ─────────────── uğursuzluğun idarəsi ───────────────

    /// <summary>
    /// Bildiriş ƏLAVƏ kanaldır — Telegram çökəndə əməliyyatın özü DAYANMAMALIDIR.
    /// Overtime hesabatı bildiriş göndərilmədiyi üçün sınmamalıdır.
    /// </summary>
    [Fact]
    public async Task Telegram_failure_does_not_break_the_caller()
    {
        var inner = new RecordingOvertimeNotifier();
        var notifier = new TelegramOvertimeNotifier(
            inner, new ThrowingBot(), new FixedClock(), NullLogger<TelegramOvertimeNotifier>.Instance);

        await notifier.NotifyOvertimeExceededAsync(Tenant, Store, new DateOnly(2026, 3, 10), 1, 1m);

        Assert.Equal(1, inner.Calls);   // audit izi YENƏ yazılıb
    }

    /// <summary>Audit izi göndərişdən ƏVVƏL yazılır — göndəriş sınsa da hadisə qalır.</summary>
    [Fact]
    public async Task Audit_line_is_written_before_delivery_is_attempted()
    {
        var order = new List<string>();
        var inner = new RecordingOvertimeNotifier(() => order.Add("log"));
        var bot = new RecordingBot(() => order.Add("send"));
        var notifier = new TelegramOvertimeNotifier(
            inner, bot, new FixedClock(), NullLogger<TelegramOvertimeNotifier>.Instance);

        await notifier.NotifyOvertimeExceededAsync(Tenant, Store, new DateOnly(2026, 3, 10), 1, 1m);

        Assert.Equal(new[] { "log", "send" }, order);
    }

    // ─────────────── xülasə mətni ───────────────

    [Fact]
    public void Digest_text_contains_the_period_and_all_lines()
    {
        var lines = new[] { "Satış: 1200", "Cərimə: 3", "Gecikmə: 5" };

        var text = TelegramDigestNotifier.BuildText(
            NewDigestConfig(), new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), lines);

        Assert.Contains("01.03.2026", text, StringComparison.Ordinal);
        Assert.Contains("31.03.2026", text, StringComparison.Ordinal);
        foreach (var line in lines) Assert.Contains(line, text, StringComparison.Ordinal);
    }

    /// <summary>Kəsilmə SÜKUTLA baş vermir — oxuyan neçə sətrin göstərilmədiyini bilir.</summary>
    [Fact]
    public void Digest_truncation_is_visible_to_the_reader()
    {
        var lines = Enumerable.Range(1, TelegramDigestNotifier.MaxLinesPerMessage + 7)
            .Select(i => $"Sətir {i}").ToArray();

        var text = TelegramDigestNotifier.BuildText(
            NewDigestConfig(), new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), lines);

        Assert.Contains("daha 7 sətir", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_digest_says_so_instead_of_sending_a_blank_message()
    {
        var text = TelegramDigestNotifier.BuildText(
            NewDigestConfig(), new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), Array.Empty<string>());

        Assert.Contains("göstərici yoxdur", text, StringComparison.Ordinal);
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    private static ReminderMessage NewReminder() => new(
        TenantId: Tenant.ToString(),
        TenantName: "Test MMC",
        ContactEmail: "muhasib@test.az",
        OffsetDays: 7,
        TitleAz: "Ödəniş xatırlatması",
        BodyAz: "Abunə müddəti yaxınlaşır.");

    private static ExecutiveDigestConfig NewDigestConfig() =>
        new(Guid.NewGuid(), Tenant, "CEO", DigestFrequency.Weekly,
            Array.Empty<DigestMetric>(), createdBy: Guid.NewGuid());

    private sealed class RecordingBot : ITelegramSupportBot
    {
        private readonly Action? _onSend;
        public RecordingBot(Action? onSend = null) => _onSend = onSend;
        public List<string> Sent { get; } = new();

        public Task<string?> SendAsync(
            string messageText, string storeName, string employeeName, string position,
            DateTimeOffset serverTime, CancellationToken ct = default)
        {
            _onSend?.Invoke();
            Sent.Add(messageText);
            return Task.FromResult<string?>("42");
        }
    }

    private sealed class ThrowingBot : ITelegramSupportBot
    {
        public Task<string?> SendAsync(
            string messageText, string storeName, string employeeName, string position,
            DateTimeOffset serverTime, CancellationToken ct = default)
            => throw new InvalidOperationException("Telegram əlçatmazdır");
    }

    private sealed class RecordingOvertimeNotifier : IOvertimeNotifier
    {
        private readonly Action? _onCall;
        public RecordingOvertimeNotifier(Action? onCall = null) => _onCall = onCall;
        public int Calls { get; private set; }

        public Task NotifyOvertimeExceededAsync(
            Guid tenantId, Guid storeId, DateOnly workDate, int employeeCount, decimal totalHours,
            CancellationToken ct = default)
        {
            _onCall?.Invoke();
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingReminderSender : IReminderSender
    {
        public int Calls { get; private set; }
        public Task SendAsync(ReminderMessage message, CancellationToken ct = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }
}
