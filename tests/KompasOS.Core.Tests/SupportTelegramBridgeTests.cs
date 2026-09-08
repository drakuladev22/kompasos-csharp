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
/// REQRESSİYA QAPISI — «texniki dəstək mesajı HƏM proqrama, HƏM Telegram-a düşür».
///
/// <para>
/// <b>Nə sınmışdı:</b> bu davranışın BÜTÜN hissələri hazır idi —
/// <c>ITelegramSupportBot</c> portu, onun Postgres-dən şifrəli token oxuyan
/// implementasiyası, <c>support_messages.telegram_ref</c>/<c>telegram_sent_at</c> sütunları,
/// <c>SupportChannelExtensions.NotifiesTelegram()</c> qapısı və <c>TELEGRAM_NOTIFY_MODE</c>
/// Root parametri. Bir tək ARALARINDAKI ÇAĞIRIŞ yox idi: <c>SupportChatUseCase</c> bot-u heç
/// vaxt çağırmırdı. Nəticədə C# portunda texniki dəstək mesajı Telegram-a HEÇ VAXT getmirdi.
/// </para>
///
/// <para>
/// <b>Niyə mövcud testlər tutmadı:</b> hamısı <c>SupportChatUseCase</c>-i beş arqumentlə
/// qururdu (Telegram-sız) və «mesaj DB-yə yazıldımı» sualını verirdi. Yazılmayan bir
/// çağırışı isə yalnız onu GÖZLƏYƏN test tutur. Bu fayl məhz o gözləntini yazır.
/// </para>
/// </summary>
public class SupportTelegramBridgeTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Texniki_kanal_Telegrama_gedir_ve_iz_yazilir()
    {
        var (uc, tickets, bot) = Build();

        var r = await uc.SendAsync(Tenant, Actor, "Kassa açılmır, kömək lazımdır",
            SupportChannel.Technical);

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Single(bot.Sent);
        Assert.Equal("Kassa açılmır, kömək lazımdır", bot.Sent[0].Body);

        // İz DB-yə yazılmalıdır — əks halda ekran «göndərilmədi» göstərər, hazırlayıcı isə
        // mesajı Telegram-da görər: iki tərəf bir-birinə zidd məlumat görür.
        Assert.Single(tickets.TelegramDeliveries);
        Assert.Equal(bot.Sent[0].Reference, tickets.TelegramDeliveries[0].Reference);
    }

    [Fact]
    public async Task Daxili_kanal_Telegrama_getmir()
    {
        var (uc, _, bot) = Build();
        await uc.SendAsync(Tenant, Actor, "CEO-ya sualım var", SupportChannel.Internal);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Filiallararasi_kanal_Telegrama_getmir()
    {
        // Şirkətdaxili trafikdir — hazırlayıcının qrupuna düşməsi məlumat sızmasıdır.
        var (uc, _, bot) = Build();
        await uc.SendAsync(Tenant, Actor, "2 nömrəli filiala sual", SupportChannel.Branch);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Deaktiv_rejimde_gonderilmir()
    {
        var (uc, _, bot) = Build(notifyMode: TelegramNotifyModeExtensions.DisabledValue);
        await uc.SendAsync(Tenant, Actor, "Texniki problem var", SupportChannel.Technical);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Yalniz_tecili_rejimi_adi_muracieti_buraxmir()
    {
        var (uc, _, bot) = Build(notifyMode: TelegramNotifyModeExtensions.UrgentOnlyValue);
        await uc.SendAsync(Tenant, Actor, "Adi sual var burada", SupportChannel.Technical);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Yalniz_tecili_rejimi_tecili_muracieti_buraxir()
    {
        var (uc, _, bot) = Build(notifyMode: TelegramNotifyModeExtensions.UrgentOnlyValue);
        await uc.SendAsync(Tenant, Actor, "Mağaza bağlıdır, təcili",
            SupportChannel.Technical, urgent: true);
        Assert.Single(bot.Sent);
    }

    [Fact]
    public async Task Namelum_rejim_gonderisi_kesmir()
    {
        // Səhv yazılmış limit sətri bütün bildirişləri sükutla kəsməməlidir — nasazlıq
        // yalnız «niyə cavab vermirsiniz?» sualı ilə üzə çıxardı.
        var (uc, _, bot) = Build(notifyMode: "hər nə isə");
        await uc.SendAsync(Tenant, Actor, "Texniki problem var", SupportChannel.Technical);
        Assert.Single(bot.Sent);
    }

    [Fact]
    public async Task Telegram_sinsa_da_mesaj_itmir()
    {
        var (uc, tickets, bot) = Build();
        bot.Throw = true;

        var r = await uc.SendAsync(Tenant, Actor, "İnternet kəsikdir deyəsən",
            SupportChannel.Technical);

        // Telegram XARİCİ rahatlıq kanalıdır: uğursuzluğu işi dayandırmır.
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Single(tickets.AppendedMessages);
        // İz YAZILMIR — ekran «göndərilmədi» göstərməlidir, uydurma iz yox.
        Assert.Empty(tickets.TelegramDeliveries);
    }

    [Fact]
    public async Task Bot_null_qaytaranda_iz_yazilmir()
    {
        // Bot səbəbi (token yox / söndürülüb / HTTP xətası) ÖZÜ loglayır və `null` qaytarır.
        var (uc, tickets, bot) = Build();
        bot.ReturnNull = true;
        await uc.SendAsync(Tenant, Actor, "Texniki problem var", SupportChannel.Technical);
        Assert.Empty(tickets.TelegramDeliveries);
    }

    [Fact]
    public async Task Baslıq_muraciet_edenin_profilindən_gelir()
    {
        var (uc, _, bot) = Build();
        await uc.SendAsync(Tenant, Actor, "Terminal işləmir", SupportChannel.Technical);

        var sent = Assert.Single(bot.Sent);
        Assert.Equal("Nizami filialı", sent.StoreName);
        Assert.Equal("Elçin Məmmədov", sent.EmployeeName);
        Assert.Equal("Satıcı", sent.Position);
    }

    [Fact]
    public async Task Profil_oxunmasa_da_mesaj_gedir()
    {
        // Başlıq bəzəkdir, məzmun işdir — profil xətası göndərişi ləğv etməməlidir.
        var (uc, _, bot) = Build(profileThrows: true);
        await uc.SendAsync(Tenant, Actor, "Terminal işləmir", SupportChannel.Technical);
        Assert.Single(bot.Sent);
    }

    // ─────────────────────────── test infrastruktur ───────────────────────────

    private static (SupportChatUseCase, StubTickets, StubBot) Build(
        string notifyMode = TelegramNotifyModeExtensions.AllValue,
        bool profileThrows = false)
    {
        var tickets = new StubTickets();
        var bot = new StubBot();
        var uc = new SupportChatUseCase(
            tickets, new StubThrottle(), new StubClock(T0), new StubPerms(true), new StubAuditSink(),
            bot, new StubLimits(notifyMode), new StubProfiles(profileThrows));
        return (uc, tickets, bot);
    }

    private sealed class StubBot : ITelegramSupportBot
    {
        public List<(string Body, string StoreName, string EmployeeName, string Position, string Reference)> Sent { get; } = new();
        public bool Throw { get; set; }
        public bool ReturnNull { get; set; }

        public Task<string?> SendAsync(string messageText, string storeName, string employeeName,
            string position, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
        {
            if (Throw) throw new InvalidOperationException("şəbəkə yoxdur");
            if (ReturnNull) return Task.FromResult<string?>(null);
            var reference = $"#msg_{Sent.Count + 1:0000}";
            Sent.Add((messageText, storeName, employeeName, position, reference));
            return Task.FromResult<string?>(reference);
        }
    }

    private sealed class StubProfiles : ISupportSenderProfileSource
    {
        private readonly bool _throws;
        public StubProfiles(bool throws) => _throws = throws;

        public Task<SupportSenderProfile?> GetAsync(
            TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
        {
            if (_throws) throw new InvalidOperationException("baza əlçatmazdır");
            return Task.FromResult<SupportSenderProfile?>(
                new SupportSenderProfile("Nizami filialı", "Elçin Məmmədov", "Satıcı"));
        }
    }

    private sealed class StubLimits : ISystemLimits
    {
        private readonly string _notifyMode;
        public StubLimits(string notifyMode) => _notifyMode = notifyMode;

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default) =>
            new(key == SystemLimitKey.TelegramNotifyMode ? _notifyMode : string.Empty);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default) => new(0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default) => new(0m);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default) => new(false);
    }

    private sealed class StubTickets : ISupportTicketRepository
    {
        public Dictionary<Guid, SupportThread> Threads { get; } = new();
        public List<(Guid TicketId, Guid? SenderId)> AppendedMessages { get; } = new();
        public List<(Guid MessageId, string Reference, DateTimeOffset SentAt)> TelegramDeliveries { get; } = new();

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);

        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c,
            bool urgent, DateTimeOffset at, Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
        {
            Threads[tid] = new SupportThread(tid, subject, SupportTicketStatus.Open, at,
                new List<SupportMessage>(), c, OpenedBy: by, IsUrgent: urgent);
            return Task.CompletedTask;
        }

        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult(Threads.TryGetValue(ticketId, out var th) ? th : null);

        public Task AppendMessageAsync(TenantScope tenantScope, Guid mid, Guid tid, Guid? sender, string body, bool fromDev,
            bool fromTg, DateTimeOffset at, CancellationToken ct = default)
        {
            AppendedMessages.Add((tid, sender));
            return Task.CompletedTask;
        }

        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<Guid?> FindOpenBranchTicketAsync(Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default)
            => Task.FromResult<Guid?>(null);

        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;

        public Task RecordTelegramDeliveryAsync(TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default)
        {
            TelegramDeliveries.Add((messageId, reference, sentAt));
            return Task.CompletedTask;
        }
    }

    private sealed class StubThrottle : ISupportThrottleRepository
    {
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task RegisterMessageAsync(Guid tenantId, Guid employeeId, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public StubClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class StubPerms : IPermissionService
    {
        private readonly bool _allow;
        public StubPerms(bool allow) => _allow = allow;

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_allow);

        // Bu test yalnız Telegram körpüsünü ölçür — icazə VERMƏ yolları onun mövzusu deyil.
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class StubAuditSink : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
