using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 3 — DƏSTƏK TƏRƏFİN CAVABI: «İKİ KANAL SİNXRON».
///
/// <para>
/// <b>Nə sınmışdı:</b> cavab yolu Core-dan ÜMUMİYYƏTLƏ keçmirdi — ekran birbaşa UI
/// qatındakı <c>ISupportInboxSource.AppendReplyAsync</c> adapterinə yazırdı. Nəticədə
/// cavab yazanda nə icazə yoxlanılırdı, nə audit sətri düşürdü, nə də Telegram-a gedirdi.
/// İşçi müraciətini Telegram-da görürdü, cavabı isə yalnız proqrama girəndə tapırdı.
/// </para>
/// </summary>
public class SupportReplyTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Opener = Guid.NewGuid();
    private static readonly Guid Ticket = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Texniki_cavab_hem_baza_hem_Telegrama_gedir()
    {
        var (uc, tickets, bot, audit) = Build(SupportChannel.Technical);

        var r = await uc.ReplyAsync(Tenant, Actor, Ticket, "Problemi həll etdik, yoxlayın");

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        // KANAL 1 — proqram daxili.
        var msg = Assert.Single(tickets.Appended);
        Assert.True(msg.IsFromDeveloper);
        Assert.Equal("Problemi həll etdik, yoxlayın", msg.Body);
        // KANAL 2 — Telegram.
        Assert.Single(bot.Sent);
        // Audit izi.
        Assert.Contains(audit.Written, a => a.StartsWith("support.reply:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Daxili_cavab_Telegrama_getmir()
    {
        // Daxili müraciət şirkətin öz CEO/HR-ına gedir — hazırlayıcının qrupunda görünməməlidir.
        var (uc, tickets, bot, _) = Build(SupportChannel.Internal);
        var r = await uc.ReplyAsync(Tenant, Actor, Ticket, "Kadr şöbəsi baxır");
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Single(tickets.Appended);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Icazesiz_aktor_cavab_yaza_bilmir()
    {
        var (uc, tickets, bot, audit) = Build(SupportChannel.Technical, allow: false);

        var r = await uc.ReplyAsync(Tenant, Actor, Ticket, "İcazəsiz cavab");

        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
        Assert.Empty(tickets.Appended);
        Assert.Empty(bot.Sent);
        Assert.Contains(audit.Written, a => a.StartsWith("support.reply.denied:", StringComparison.Ordinal));
    }

    [Fact]
    public void Kanala_gore_ferqli_icaze_teleb_olunur()
    {
        // Texniki dəstəyə baxan vendor işçisi müştərinin kadr şikayətlərini oxumamalıdır.
        Assert.Equal(Permission.CanViewTechnicalSupport,
            SupportChatUseCase.RequiredReplyPermission(SupportChannel.Technical));
        Assert.Equal(Permission.CanViewInternalRequests,
            SupportChatUseCase.RequiredReplyPermission(SupportChannel.Internal));
        Assert.Equal(Permission.CanUseBranchChat,
            SupportChatUseCase.RequiredReplyPermission(SupportChannel.Branch));
    }

    [Fact]
    public async Task Tapilmayan_bilet_NotFound_qaytarir()
    {
        var (uc, tickets, _, _) = Build(SupportChannel.Technical, threadExists: false);
        var r = await uc.ReplyAsync(Tenant, Actor, Ticket, "Cavab yazıram");
        Assert.Equal(SupportChatOutcome.NotFound, r.Outcome);
        Assert.Empty(tickets.Appended);
    }

    [Fact]
    public async Task Qisa_cavab_redd_olunur()
    {
        var (uc, tickets, bot, _) = Build(SupportChannel.Technical);
        var r = await uc.ReplyAsync(Tenant, Actor, Ticket, "x");
        Assert.Equal(SupportChatOutcome.InvalidBody, r.Outcome);
        Assert.Empty(tickets.Appended);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Cavab_statusu_OZ_BASINA_deyismir()
    {
        // Cavab yazmaq «həll olundu» demək deyil — keçid operatorun AÇIQ qərarıdır.
        var (uc, tickets, _, _) = Build(SupportChannel.Technical);
        await uc.ReplyAsync(Tenant, Actor, Ticket, "Baxırıq, bir az gözləyin");
        Assert.Empty(tickets.StatusChanges);
    }

    [Fact]
    public async Task Baglanmis_bilete_yazilan_qeyd_Telegrama_tekrar_dusmur()
    {
        // Məsələ həll olunub; bildiriş yenidən diqqət tələb edərdi.
        var (uc, tickets, bot, _) = Build(SupportChannel.Technical, status: SupportTicketStatus.Closed);
        var r = await uc.ReplyAsync(Tenant, Actor, Ticket, "Arxiv qeydi əlavə edirəm");
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Single(tickets.Appended);
        Assert.Empty(bot.Sent);
    }

    // ─────────────────────────── infrastruktur ───────────────────────────

    private static (SupportChatUseCase, StubTickets, StubBot, StubAudit) Build(
        SupportChannel channel,
        bool allow = true,
        bool threadExists = true,
        SupportTicketStatus status = SupportTicketStatus.Open)
    {
        var tickets = new StubTickets();
        if (threadExists)
        {
            tickets.Threads[Ticket] = new SupportThread(
                Ticket, "Kassa açılmır", status, T0,
                new List<SupportMessage>(), channel, OpenedBy: Opener);
        }

        var bot = new StubBot();
        var audit = new StubAudit();
        var uc = new SupportChatUseCase(
            tickets, new StubThrottle(), new StubClock(T0), new StubPerms(allow), audit,
            bot, new StubLimits(), new StubProfiles());
        return (uc, tickets, bot, audit);
    }

    private sealed class StubTickets : ISupportTicketRepository
    {
        public Dictionary<Guid, SupportThread> Threads { get; } = new();
        public List<(Guid TicketId, string Body, bool IsFromDeveloper)> Appended { get; } = new();
        public List<SupportTicketStatus> StatusChanges { get; } = new();

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task<Guid?> FindOpenBranchTicketAsync(Guid t, Guid a, Guid b, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c,
            bool urgent, DateTimeOffset at, Guid? from, Guid? to, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;

        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult(Threads.TryGetValue(ticketId, out var th) ? th : null);

        public Task AppendMessageAsync(TenantScope tenantScope, Guid mid, Guid tid, Guid? sender, string body, bool fromDev,
            bool fromTg, DateTimeOffset at, CancellationToken ct = default)
        {
            Appended.Add((tid, body, fromDev));
            return Task.CompletedTask;
        }

        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
        {
            StatusChanges.Add(status);
            return Task.CompletedTask;
        }

        public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordTelegramDeliveryAsync(TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class StubBot : ITelegramSupportBot
    {
        public List<string> Sent { get; } = new();
        public Task<string?> SendAsync(string messageText, string storeName, string employeeName,
            string position, DateTimeOffset serverTime, CancellationToken ct = default)
        {
            Sent.Add(messageText);
            return Task.FromResult<string?>("#msg_0001");
        }
    }

    private sealed class StubProfiles : ISupportSenderProfileSource
    {
        public Task<SupportSenderProfile?> GetAsync(TenantScope s, Guid id, CancellationToken ct = default) =>
            Task.FromResult<SupportSenderProfile?>(
                new SupportSenderProfile("Filial A", "Elçin Məmmədov", "Satıcı", null));
    }

    private sealed class StubLimits : ISystemLimits
    {
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(key == SystemLimitKey.TelegramNotifyMode ? TelegramNotifyModeExtensions.AllValue : string.Empty);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(true);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(0m);
    }

    private sealed class StubThrottle : ISupportThrottleRepository
    {
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task RegisterMessageAsync(Guid t, Guid e, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public StubClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class StubPerms : IPermissionService
    {
        private readonly bool _allow;
        public StubPerms(bool allow) => _allow = allow;
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<string> Written { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Written.Add(action);
            return Task.CompletedTask;
        }
    }
}
