using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 8 — <see cref="PaymentRemindersUseCase"/>.
/// Kritik invariantlar:
/// (1) sabit cədvəl (T-7/-3/-1/+1/+7);
/// (2) müddətsiz lisenziya xatırlatma ALMIR;
/// (3) idempotentlik — eyni mərhələ iki dəfə göndərilmir;
/// (4) bir müştəriyə uğursuzluq DİGƏRLƏRİNİ dayandırmır.
/// </summary>
public class PaymentRemindersUseCaseTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 3, 10);

    [Fact]
    public void BuildMessage_Null_When_No_Expiry()
    {
        var billing = new TenantBilling("T1", "Bakı", "a@b.az", ExpiresOn: null);
        Assert.Null(PaymentRemindersUseCase.BuildMessage(billing, Today));
    }

    [Fact]
    public void BuildMessage_Returns_Message_On_T_Minus_7()
    {
        var billing = new TenantBilling("T1", "Bakı", "a@b.az", Today.AddDays(7));
        var msg = PaymentRemindersUseCase.BuildMessage(billing, Today);
        Assert.NotNull(msg);
        Assert.Equal(-7, msg!.OffsetDays);
        Assert.False(msg.IsOverdue);
    }

    [Fact]
    public void BuildMessage_Returns_Overdue_On_T_Plus_1()
    {
        var billing = new TenantBilling("T1", "Bakı", "a@b.az", Today.AddDays(-1));
        var msg = PaymentRemindersUseCase.BuildMessage(billing, Today);
        Assert.NotNull(msg);
        Assert.Equal(1, msg!.OffsetDays);
        Assert.True(msg.IsOverdue);
    }

    [Fact]
    public void BuildMessage_Null_On_Non_Milestone_Day()
    {
        // T-2 mərhələsi yoxdur.
        var billing = new TenantBilling("T1", "Bakı", "a@b.az", Today.AddDays(2));
        Assert.Null(PaymentRemindersUseCase.BuildMessage(billing, Today));
    }

    [Fact]
    public async Task Run_Skips_Already_Sent()
    {
        var log = new InMemoryLog();
        var sender = new SpySender();
        var uc = new PaymentRemindersUseCase(sender, log);
        var billing = new TenantBilling("T1", "Bakı", "a@b.az", Today.AddDays(7));
        var stageKey = $"T1:-7";
        await log.MarkSentAsync(stageKey, Now);

        var run = await uc.RunAsync(new[] { billing }, Now);
        Assert.Empty(run.Sent);
        Assert.Equal(1, run.SkippedAlreadySent);
        Assert.False(sender.Called);
    }

    [Fact]
    public async Task Run_Failed_Send_Does_Not_Mark_And_Does_Not_Stop_Others()
    {
        var log = new InMemoryLog();
        var sender = new SpySender(failFor: "T1");
        var uc = new PaymentRemindersUseCase(sender, log);
        var billings = new[]
        {
            new TenantBilling("T1", "Bakı", "a@b.az", Today.AddDays(7)),
            new TenantBilling("T2", "Gəncə", "c@d.az", Today.AddDays(7)),
        };

        var run = await uc.RunAsync(billings, Now);
        Assert.Contains("T1", run.Failed);
        Assert.Single(run.Sent);
        Assert.False(await log.WasSentAsync("T1:-7"));
        Assert.True(await log.WasSentAsync("T2:-7"));
    }

    private sealed class InMemoryLog : ISentReminderLog
    {
        private readonly ConcurrentDictionary<string, DateTimeOffset> _sent = new();
        public Task<bool> WasSentAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_sent.ContainsKey(key));
        public Task MarkSentAsync(string key, DateTimeOffset when, CancellationToken ct = default)
        { _sent[key] = when; return Task.CompletedTask; }
    }

    private sealed class SpySender : IReminderSender
    {
        private readonly string? _failFor;
        public bool Called { get; private set; }
        public List<string> SentTenants { get; } = new();
        public SpySender(string? failFor = null) => _failFor = failFor;
        public Task SendAsync(ReminderMessage msg, CancellationToken ct = default)
        {
            Called = true;
            if (msg.TenantId == _failFor) throw new InvalidOperationException("SMTP down");
            SentTenants.Add(msg.TenantId);
            return Task.CompletedTask;
        }
    }
}
