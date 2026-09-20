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
/// FİLİAL DANIŞIĞI — EYNİ CÜTLÜK ÜÇÜN BİR AÇIQ BİLET (SELECT→INSERT yarışı).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SendToBranchAsync</c> danışığı iki addımda qurur — əvvəl
/// <c>FindOpenBranchTicketAsync</c> (SELECT), sonra <c>OpenTicketAsync</c> (INSERT).
/// Aralarında nə tranzaksiya, nə kilid var və hər addım AYRI bağlantıdadır. A filialı B-yə,
/// EYNİ ANDA B filialı A-ya yazanda hər iki SELECT <c>null</c> qaytarır və hər ikisi bilet
/// açır — eyni cütlük üçün İKİ açıq danışıq. Sonrakı mesajlar
/// <c>ORDER BY created_at DESC LIMIT 1</c> ilə yalnız daha yenisinə düşür, köhnə biletdəki
/// yazışma YETİM qalır və «bütün loglar bir yerdə» tələbi pozulur.
/// </para>
///
/// <para>
/// <b>Müdafiə İKİ yerdədir</b> (CLAUDE.md §5): DB-də <c>uq_support_branch_open_pair</c>
/// qismən unikal indeksi (010 miqrasiyası), kodda isə bu faylda sınanan «oxu-yenidən»
/// naxışı. Bu testlər KOD yarısını sübut edir — DB yarısını
/// <c>BranchPairUniquenessContractTests</c> (Infrastructure) yoxlayır.
/// </para>
///
/// <para>
/// <b>Niyə yarış stub ilə modelləşdirilir:</b> real qoşa-yazma yarışı deterministik
/// təkrarlana bilməz. Burada yoxlanan şey yarışın ÖZÜ deyil — <b>uduzan tərəfin davranışı</b>:
/// indeks pozuntusunu aldıqda use-case nə edir. Stub məhz həmin siqnalı
/// (<see cref="DuplicateBranchConversationException"/>) verir.
/// </para>
/// </summary>
public class BranchConversationRaceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid StoreA = Guid.NewGuid();
    private static readonly Guid StoreB = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────── yarışı UDUZAN tərəf ───────────────────────

    [Fact]
    public async Task Yarisi_uduzan_teref_QALIBIN_biletine_yazir()
    {
        // Uduzan tərəfin niyyəti «B ilə danışığa yaz» idi, «məhz MƏNİM biletimi yarat» deyil.
        var winner = Guid.NewGuid();
        var (uc, tickets, _) = Build();
        tickets.LoseRaceTo = winner;

        var r = await Send(uc);

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);

        // Mesaj QALİBİN biletinə düşür — yeni, yetim bilet yaranmır.
        var appended = Assert.Single(tickets.Appended);
        Assert.Equal(winner, appended.TicketId);
    }

    [Fact]
    public async Task Yarisi_uduzan_teref_istifadeciye_XETA_gostermir()
    {
        // Uduzanı xəta ilə dayandırsaydıq, o, eyni düyməni ikinci dəfə basanda onsuz da
        // qalibin biletinə düşəcəkdi — yəni xəta bir artıq klik tələb edərdi, heç nəyi
        // qorumadan.
        var (uc, tickets, _) = Build();
        tickets.LoseRaceTo = Guid.NewGuid();

        var r = await Send(uc);

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task Yarisi_uduzsaq_da_istirakcilar_yazilir()
    {
        // Qalib bileti INSERT edib, iştirakçıları hələ yazmamış ola bilər — o pəncərədə
        // bizim mesajımız görünürlük sətri OLMAYAN biletə düşərdi və qarşı filial öz
        // danışığını görməzdi (RLS iştirakçılara baxır).
        var winner = Guid.NewGuid();
        var (uc, tickets, _) = Build();
        tickets.LoseRaceTo = winner;

        await Send(uc);

        var participants = tickets.Participants[winner];
        Assert.Contains(StoreA, participants);
        Assert.Contains(StoreB, participants);
    }

    [Fact]
    public async Task Yarisda_uduzmaq_auditde_AYRICA_gorunur()
    {
        // Eyni açarla yazsaydıq, jurnalda bir cütlük üçün iki «opened» sətri görünər və
        // dublikat qüsurunun GERİ QAYITDIĞI təəssüratı yaranardı.
        var winner = Guid.NewGuid();
        var (uc, tickets, audit) = Build();
        tickets.LoseRaceTo = winner;

        await Send(uc);

        Assert.Contains($"support.branch.joined_race:{winner}", audit.Written);
        Assert.DoesNotContain(audit.Written, a => a.StartsWith("support.branch.opened", StringComparison.Ordinal));
    }

    // ─────────────────────── qalib DƏRHAL bağlayarsa ───────────────────────

    [Fact]
    public async Task Qalib_bilet_derhal_baglansa_SUKUTLA_yeni_bilet_acilmir()
    {
        // Qismən indeks yalnız AÇIQ biletləri əhatə edir. Qalib bilet indeks pozuntusu ilə
        // yenidən-oxu arasında bağlanarsa, oxu boş qayıdır. Bu halda sükutla yeni bilet
        // açmaq məhz aradan qaldırdığımız dublikatı geri gətirərdi.
        var (uc, tickets, _) = Build();
        tickets.LoseRaceTo = Guid.NewGuid();
        tickets.WinnerVanishes = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(uc));

        // Nə mesaj yazılır, nə də bilet açılır — sükutlu «uğur» YOXDUR.
        Assert.Empty(tickets.Appended);
        Assert.Empty(tickets.Opened);
    }

    [Fact]
    public async Task Qalib_itdikde_sebeb_ISTIFADECIYE_deyilir()
    {
        // Fail-loud: istifadəçi nə baş verdiyini və nə edəcəyini oxuyur.
        var (uc, tickets, _) = Build();
        tickets.LoseRaceTo = Guid.NewGuid();
        tickets.WinnerVanishes = true;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(uc));

        Assert.Contains("təkrar göndərin", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Orijinal səbəb itmir — diaqnostika zənciri qırılmır.
        Assert.IsType<DuplicateBranchConversationException>(ex.InnerException);
    }

    // ─────────────────────── yarış YOXDURSA ───────────────────────

    [Fact]
    public async Task Yarish_yoxdursa_normal_bilet_acilir_ve_iz_deyismir()
    {
        // Reqressiya qapısı: düzəliş adi yolu dəyişməməlidir.
        var (uc, tickets, audit) = Build();

        var r = await Send(uc);

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        var opened = Assert.Single(tickets.Opened);
        Assert.Contains($"support.branch.opened:{opened.TicketId}", audit.Written);
        Assert.DoesNotContain(audit.Written, a => a.Contains("joined_race", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Namelum_unikal_pozuntu_UDULMUR()
    {
        // Yalnız `uq_support_branch_open_pair` «yarış» kimi oxunur. Başqa səbəbdən gələn
        // istisna sükutla yarış sayılsaydı, mesaj SƏHV biletə yazıla bilərdi — ona görə
        // tanınmayan istisna olduğu kimi yuxarı buraxılır (fail-loud).
        var (uc, tickets, _) = Build();
        tickets.ThrowOnOpen = new InvalidOperationException("birincili açar toqquşması");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(uc));

        Assert.Equal("birincili açar toqquşması", ex.Message);
        Assert.Empty(tickets.Appended);
    }

    // ─────────────────────── istisna tipinin özü ───────────────────────

    [Fact]
    public void Istisna_diaqnostika_ucun_cutlugu_dasiyir()
    {
        // Jurnalda «hansı iki filial» sualı cavabsız qalmamalıdır.
        var inner = new Exception("23505");
        var ex = new DuplicateBranchConversationException("mesaj", Tenant, StoreA, StoreB, inner);

        Assert.Equal(Tenant, ex.TenantId);
        Assert.Equal(StoreA, ex.FromStoreId);
        Assert.Equal(StoreB, ex.ToStoreId);
        Assert.Same(inner, ex.InnerException);
    }

    // ─────────────────────────── infrastruktur ───────────────────────────

    private static Task<SupportChatResult> Send(SupportChatUseCase uc) =>
        uc.SendToBranchAsync(Tenant, Actor, SystemRole.StoreManager,
            "Mal ötürülməsi barədə sual", StoreA, StoreB);

    private static (SupportChatUseCase, StubTickets, StubAudit) Build()
    {
        var tickets = new StubTickets();
        var audit = new StubAudit();
        var uc = new SupportChatUseCase(
            tickets,
            new StubThrottle(),
            new StubClock(),
            new StubPerms(),
            audit,
            new StubBot(),
            new StubLimits(),
            new StubProfiles());
        return (uc, tickets, audit);
    }

    /// <summary>
    /// Yarışı modelləşdirir: <see cref="LoseRaceTo"/> qoyulubsa İLK <c>OpenTicketAsync</c>
    /// çağırışı indeks pozuntusu atır və sonrakı <c>FindOpenBranchTicketAsync</c> qalibin
    /// biletini qaytarır — yəni «bizdən əvvəl kimsə açdı» ssenarisi.
    /// </summary>
    private sealed class StubTickets : ISupportTicketRepository
    {
        public List<(Guid TicketId, SupportChannel Channel)> Opened { get; } = new();
        public List<(Guid TicketId, Guid? SenderId)> Appended { get; } = new();
        public Dictionary<Guid, List<Guid>> Participants { get; } = new();
        public Dictionary<Guid, SupportThread> Threads { get; } = new();

        /// <summary>Doludursa INSERT yarışı uduzur və bu bilet «qalib» sayılır.</summary>
        public Guid? LoseRaceTo { get; set; }

        /// <summary>Qalib bilet yenidən-oxuya qədər bağlanır (qismən indeksdən çıxır).</summary>
        public bool WinnerVanishes { get; set; }

        /// <summary>Yarışdan BAŞQA səbəbdən atılan istisna.</summary>
        public Exception? ThrowOnOpen { get; set; }

        private bool _raceConsumed;

        public Task<Guid?> FindOpenBranchTicketAsync(Guid tenantId, Guid fromStoreId, Guid toStoreId,
            CancellationToken ct = default)
        {
            // İLK oxu (INSERT-dən əvvəl) həmişə boşdur — yarışın şərti budur.
            // İKİNCİ oxu (pozuntudan sonra) qalibi qaytarır, WinnerVanishes halında isə yox.
            if (!_raceConsumed) return Task.FromResult<Guid?>(null);
            return Task.FromResult(WinnerVanishes ? null : LoseRaceTo);
        }

        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c,
            bool urgent, DateTimeOffset at, Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
        {
            if (ThrowOnOpen is not null) throw ThrowOnOpen;

            if (LoseRaceTo is Guid winner && !_raceConsumed)
            {
                _raceConsumed = true;

                // Qalibin bileti onsuz da mövcuddur — yenidən-oxu onu tapa bilsin.
                Threads[winner] = new SupportThread(winner, subject, SupportTicketStatus.Open, at,
                    new List<SupportMessage>(), SupportChannel.Branch, OpenedBy: by,
                    FromStoreId: fromStoreId, ToStoreId: toStoreId);

                throw new DuplicateBranchConversationException(
                    "uq_support_branch_open_pair", t,
                    fromStoreId ?? Guid.Empty, toStoreId ?? Guid.Empty);
            }

            Opened.Add((tid, c));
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

        public Task AppendMessageAsync(TenantScope tenantScope, Guid mid, Guid tid, Guid? sender, string body,
            bool fromDev, bool fromTg, DateTimeOffset at, CancellationToken ct = default)
        {
            Appended.Add((tid, sender));
            return Task.CompletedTask;
        }

        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult(Threads.TryGetValue(ticketId, out var th) ? th : null);

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status,
            DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RecordTelegramDeliveryAsync(TenantScope tenantScope, Guid messageId, string reference,
            DateTimeOffset sentAt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubProfiles : ISupportSenderProfileSource
    {
        public Task<SupportSenderProfile?> GetAsync(TenantScope tenantScope, Guid employeeId,
            CancellationToken ct = default) =>
            Task.FromResult<SupportSenderProfile?>(
                new SupportSenderProfile("Filial A", "Elçin Məmmədov", "Mağaza müdiri", StoreA));
    }

    private sealed class StubLimits : ISystemLimits
    {
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(key == SystemLimitKey.InterBranchAllowedRoles
                ? InterBranchChatPolicy.EveryoneValue
                : string.Empty);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(key == SystemLimitKey.InterBranchChatEnabled);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(0m);
    }

    private sealed class StubBot : ITelegramSupportBot
    {
        public Task<string?> SendAsync(string messageText, string storeName, string employeeName,
            string position, DateTimeOffset serverTime, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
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
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class StubPerms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<string> Written { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Written.Add(action); return Task.CompletedTask; }
    }
}
