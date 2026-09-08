using System;
using System.Collections.Generic;
using System.Linq;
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
/// FİLİALLAR ARASI DANIŞIQ — beş qapının hər biri ayrıca sübut olunur.
///
/// <para>
/// <b>Niyə qapıların hamısı test olunur:</b> onlardan ikisi (mənbə filialın yoxlanması və
/// rol həddi) təhlükəsizlik qapısıdır. Səssizcə «həmişə true» qaytaran qapı funksional
/// testlərdə görünmür — çünki müsbət hal ONSUZ DA keçir. Yalnız MƏNFİ halı gözləyən test
/// belə bir sınığı tuta bilər.
/// </para>
/// </summary>
public class InterBranchChatTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid StoreA = Guid.NewGuid();
    private static readonly Guid StoreB = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── qapılar ───────────────────────────

    [Fact]
    public async Task Modul_sondurulubse_danisiq_baslamir()
    {
        var (uc, tickets, _) = Build(enabled: false);
        var r = await Send(uc);
        Assert.Equal(SupportChatOutcome.ModuleDisabled, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    [Fact]
    public async Task Rol_heddinden_asagi_rol_danisiq_baslada_bilmir()
    {
        var (uc, tickets, _) = Build(allowedRoles: InterBranchChatPolicy.AdminValue);
        var r = await Send(uc, role: SystemRole.Seller);
        Assert.Equal(SupportChatOutcome.RoleNotAllowed, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    [Fact]
    public async Task Rol_heddinden_yuxari_rol_baslada_bilir()
    {
        // RoleGuard semantikası: KİÇİK ordinal = YÜKSƏK səlahiyyət. CEO(1) < Admin(2).
        var (uc, _, _) = Build(allowedRoles: InterBranchChatPolicy.AdminValue);
        var r = await Send(uc, role: SystemRole.Ceo);
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task Hamisi_heddi_her_rolu_buraxir()
    {
        var (uc, _, _) = Build(allowedRoles: InterBranchChatPolicy.EveryoneValue);
        var r = await Send(uc, role: SystemRole.Seller);
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task Namelum_rol_heddi_qapini_baglamir()
    {
        // Səhv yazılmış limit sətri funksiyanı sükutla söndürməməlidir.
        var (uc, _, _) = Build(allowedRoles: "nə isə səhv");
        var r = await Send(uc, role: SystemRole.Seller);
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task Rol_heddi_MOVCUD_danisiga_cavab_yazmagi_bloklamir()
    {
        // Hədd «kim BAŞLADA bilər» sualına aiddir. Hər mesaja tətbiq olunsaydı, müdirin
        // başladığı danışıqda növbəçi satıcı cavab verə bilməzdi və qarşı filial müdir
        // gələnə qədər gözləyərdi — söhbətin yarısını bloklamaq onu söhbət olmaqdan çıxarır.
        var (uc, tickets, _) = Build(allowedRoles: InterBranchChatPolicy.AdminValue);
        tickets.OpenBranchTicket = Guid.NewGuid();

        var r = await Send(uc, role: SystemRole.Seller);

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Single(tickets.Appended);
    }

    [Fact]
    public async Task Icaze_flagi_olmayan_isci_yaza_bilmir()
    {
        var (uc, tickets, _) = Build(allow: false);
        var r = await Send(uc);
        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    [Fact]
    public async Task Eyni_filial_ozu_ile_danisa_bilmir()
    {
        var (uc, tickets, _) = Build();
        var r = await uc.SendToBranchAsync(Tenant, Actor, SystemRole.StoreManager,
            "Salam necəsiniz", StoreA, StoreA);
        Assert.Equal(SupportChatOutcome.InvalidBranchTarget, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    [Fact]
    public async Task Bos_hedef_filial_redd_olunur()
    {
        var (uc, _, _) = Build();
        var r = await uc.SendToBranchAsync(Tenant, Actor, SystemRole.StoreManager,
            "Salam necəsiniz", StoreA, Guid.Empty);
        Assert.Equal(SupportChatOutcome.InvalidBranchTarget, r.Outcome);
    }

    // ─────────────────────── mənbə filialın etibarı ───────────────────────

    [Fact]
    public async Task Basqa_filialin_adindan_yazmaq_olmur()
    {
        // Aktor B filialındadır, lakin A-nın adından yazmağa çalışır.
        var (uc, tickets, _) = Build(actorStoreId: StoreB);
        var r = await uc.SendToBranchAsync(Tenant, Actor, SystemRole.StoreManager,
            "Salam necəsiniz", StoreA, StoreB);
        Assert.Equal(SupportChatOutcome.NotMemberOfSourceStore, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    [Fact]
    public async Task Merkezi_ofis_isciisi_istenilen_filialin_adindan_yaza_bilir()
    {
        // `employees.store_id IS NULL` — CEO/Admin/HR. Bu fakt da SERVER sətrindəndir.
        var (uc, _, _) = Build(centralOffice: true);
        var r = await Send(uc, role: SystemRole.Ceo);
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task Isci_setri_tapilmasa_yazmaq_olmur()
    {
        var (uc, tickets, _) = Build(profileMissing: true);
        var r = await Send(uc);
        Assert.Equal(SupportChatOutcome.NotMemberOfSourceStore, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    // ─────────────────────────── davranış ───────────────────────────

    [Fact]
    public async Task Yeni_danisiq_hər_iki_filiali_istirakci_yazir()
    {
        var (uc, tickets, _) = Build();
        await Send(uc);

        var ticketId = Assert.Single(tickets.Opened).TicketId;
        var participants = tickets.Participants[ticketId];
        Assert.Contains(StoreA, participants);
        Assert.Contains(StoreB, participants);
    }

    [Fact]
    public async Task Yeni_danisiq_terefleri_yazir()
    {
        var (uc, tickets, _) = Build();
        await Send(uc);

        var opened = Assert.Single(tickets.Opened);
        Assert.Equal(SupportChannel.Branch, opened.Channel);
        Assert.Equal(StoreA, opened.FromStoreId);
        Assert.Equal(StoreB, opened.ToStoreId);
    }

    [Fact]
    public async Task Movcud_danisiq_tekrar_istifade_olunur()
    {
        var (uc, tickets, _) = Build();
        var existing = Guid.NewGuid();
        tickets.OpenBranchTicket = existing;

        await Send(uc);

        Assert.Empty(tickets.Opened);
        Assert.Contains(tickets.Appended, m => m.TicketId == existing);
    }

    [Fact]
    public async Task Filial_danisigi_Telegrama_getmir()
    {
        // Şirkətdaxili trafik hazırlayıcının qrupuna düşməməlidir.
        var (uc, _, bot) = Build();
        await Send(uc);
        Assert.Empty(bot.Sent);
    }

    [Fact]
    public async Task Suret_heddi_biletin_acilmasini_da_dayandirir()
    {
        var (uc, tickets, _) = Build(lockedUntil: T0.AddMinutes(5));
        var r = await Send(uc);
        Assert.Equal(SupportChatOutcome.RateLimited, r.Outcome);
        Assert.Empty(tickets.Opened);
        Assert.Empty(tickets.Appended);
    }

    [Fact]
    public async Task Qisa_mesaj_redd_olunur_ve_bilet_acilmir()
    {
        var (uc, tickets, _) = Build();
        var r = await uc.SendToBranchAsync(Tenant, Actor, SystemRole.StoreManager, "x", StoreA, StoreB);
        Assert.Equal(SupportChatOutcome.InvalidBody, r.Outcome);
        Assert.Empty(tickets.Opened);
    }

    // ─────────────────────────── siyasət vahidi ───────────────────────────

    [Theory]
    [InlineData(InterBranchChatPolicy.EveryoneValue, SystemRole.Seller, true)]
    [InlineData(InterBranchChatPolicy.StoreManagerValue, SystemRole.Seller, false)]
    [InlineData(InterBranchChatPolicy.StoreManagerValue, SystemRole.StoreManager, true)]
    [InlineData(InterBranchChatPolicy.StoreManagerValue, SystemRole.Ceo, true)]
    [InlineData(InterBranchChatPolicy.AdminValue, SystemRole.StoreManager, false)]
    [InlineData(InterBranchChatPolicy.AdminValue, SystemRole.Admin, true)]
    [InlineData(InterBranchChatPolicy.CeoValue, SystemRole.Admin, false)]
    [InlineData(InterBranchChatPolicy.CeoValue, SystemRole.Root, true)]
    [InlineData("", SystemRole.Seller, true)]
    public void Rol_heddi_ierarxiyaya_uygun_isleyir(string threshold, SystemRole role, bool expected)
        => Assert.Equal(expected, InterBranchChatPolicy.CanStart(threshold, role));

    // ─────────────────────────── infrastruktur ───────────────────────────

    private static Task<SupportChatResult> Send(
        SupportChatUseCase uc, SystemRole role = SystemRole.StoreManager) =>
        uc.SendToBranchAsync(Tenant, Actor, role, "Mal ötürülməsi barədə sual", StoreA, StoreB);

    private static (SupportChatUseCase, StubTickets, StubBot) Build(
        bool allow = true,
        bool enabled = true,
        string allowedRoles = InterBranchChatPolicy.EveryoneValue,
        Guid? actorStoreId = null,
        bool centralOffice = false,
        bool profileMissing = false,
        DateTimeOffset? lockedUntil = null)
    {
        // Defolt: aktor A filialının işçisidir (mənbə ilə eyni).
        // `actorStoreId: null` AÇIQ şəkildə «mərkəzi ofis» deməkdir, ona görə çağıranın
        // NULL verib-vermədiyini ayrıca bayraqla ayırırıq — `??` onu StoreA-ya çevirərdi.
        Guid? storeId = profileMissing ? null
            : actorStoreId.HasValue ? actorStoreId
            : centralOffice ? null
            : StoreA;

        var tickets = new StubTickets();
        var bot = new StubBot();
        var uc = new SupportChatUseCase(
            tickets,
            new StubThrottle(lockedUntil),
            new StubClock(T0),
            new StubPerms(allow),
            new StubAudit(),
            bot,
            new StubLimits(enabled, allowedRoles),
            new StubProfiles(storeId, profileMissing));
        return (uc, tickets, bot);
    }

    private sealed class StubProfiles : ISupportSenderProfileSource
    {
        private readonly Guid? _storeId;
        private readonly bool _missing;
        public StubProfiles(Guid? storeId, bool missing) { _storeId = storeId; _missing = missing; }

        public Task<SupportSenderProfile?> GetAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(_missing
                ? null
                : new SupportSenderProfile("Filial A", "Elçin Məmmədov", "Mağaza müdiri", _storeId));
    }

    private sealed class StubLimits : ISystemLimits
    {
        private readonly bool _enabled;
        private readonly string _roles;
        public StubLimits(bool enabled, string roles) { _enabled = enabled; _roles = roles; }

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(key == SystemLimitKey.InterBranchAllowedRoles ? _roles : string.Empty);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(key == SystemLimitKey.InterBranchChatEnabled && _enabled);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(0m);
    }

    private sealed class StubTickets : ISupportTicketRepository
    {
        public List<(Guid TicketId, SupportChannel Channel, Guid? FromStoreId, Guid? ToStoreId)> Opened { get; } = new();
        public List<(Guid TicketId, Guid? SenderId)> Appended { get; } = new();
        public Dictionary<Guid, List<Guid>> Participants { get; } = new();
        public Dictionary<Guid, SupportThread> Threads { get; } = new();

        /// <summary>Doludursa <see cref="FindOpenBranchTicketAsync"/> onu qaytarır.</summary>
        public Guid? OpenBranchTicket { get; set; }

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);

        public Task<Guid?> FindOpenBranchTicketAsync(Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default) =>
            Task.FromResult(OpenBranchTicket);

        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c,
            bool urgent, DateTimeOffset at, Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
        {
            Opened.Add((tid, c, fromStoreId, toStoreId));
            Threads[tid] = new SupportThread(tid, subject, SupportTicketStatus.Open, at,
                new List<SupportMessage>(), c, OpenedBy: by, IsUrgent: urgent,
                FromStoreId: fromStoreId, ToStoreId: toStoreId);
            return Task.CompletedTask;
        }

        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default)
        {
            Participants[ticketId] = storeIds.ToList();
            return Task.CompletedTask;
        }

        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult(Threads.TryGetValue(ticketId, out var th) ? th : null);

        public Task AppendMessageAsync(TenantScope tenantScope, Guid mid, Guid tid, Guid? sender, string body, bool fromDev,
            bool fromTg, DateTimeOffset at, CancellationToken ct = default)
        {
            Appended.Add((tid, sender));
            return Task.CompletedTask;
        }

        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
            => Task.CompletedTask;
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

    private sealed class StubThrottle : ISupportThrottleRepository
    {
        private readonly DateTimeOffset? _locked;
        public StubThrottle(DateTimeOffset? locked) => _locked = locked;
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(_locked);
        public Task RegisterMessageAsync(Guid tenantId, Guid employeeId, DateTimeOffset at, CancellationToken ct = default) =>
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
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class StubAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
