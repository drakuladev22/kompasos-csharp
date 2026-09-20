using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// <c>SetStatusAsync</c> İCAZƏ QAPISI — söhbəti bağlamaq/bərpa etmək səlahiyyət tələb edir.
///
/// <para>
/// <b>Nə sınmışdı:</b> qardaş metodların hamısında icazə qapısı var idi
/// (<c>SendAsync</c> → <c>can_contact_support</c>, <c>SendToBranchAsync</c> →
/// <c>can_use_branch_chat</c>, <c>ReplyAsync</c> → kanala görə flag), lakin
/// <c>SetStatusAsync</c>-də HEÇ BİRİ yox idi. Yeganə maneə UI marşrutu idi — marşrut isə
/// domen qapısı deyil: ekran qatından kənar hər çağıran öz tenant-ındakı İSTƏNİLƏN bileti
/// bağlaya bilərdi.
/// </para>
///
/// <para>
/// <b>Niyə bu testlər olmasa sınıq GÖRÜNMÜR:</b> müsbət hal (icazəsi olan operator
/// söhbəti bağlayır) qapı olmadan da keçir — mövcud <c>SupportChatUseCaseTests</c>
/// məhz bunu yoxlayırdı və qapının yoxluğunu illərlə görməzdi. Sınığı yalnız MƏNFİ halı
/// gözləyən test tuta bilər.
/// </para>
/// </summary>
public class SupportStatusPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── qapının özü ───────────────────────────

    [Fact]
    public async Task Icazesiz_aktor_sohbeti_BAGLAYA_bilmir()
    {
        var (uc, tickets, _) = Build(SupportChannel.Technical, granted: Array.Empty<Permission>());

        var r = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Closed);

        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);

        // Rədd SÜKUTLA «heç nə etmə» deyil — mutasiya HEÇ baş verməməlidir.
        Assert.Empty(tickets.StatusChanges);
    }

    [Fact]
    public async Task Redd_halinda_mesaj_GOVDELERI_qaytarilmir()
    {
        // «Bölməni görmək = icazəyə malik olmaq» (CLAUDE.md §0). `SupportThread` mesaj
        // gövdələrini daşıyır; onu rədd cavabında qaytarmaq rədd yolunu məzmun kanalına
        // çevirərdi — yəni qapı formal olaraq işləyər, praktikada isə heç nəyi qorumazdı.
        var (uc, tickets, _) = Build(SupportChannel.Internal, granted: Array.Empty<Permission>());

        var r = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Closed);

        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
        Assert.Null(r.Thread);
    }

    [Fact]
    public async Task Cavab_yolunda_da_redd_MEZMUN_qaytarmir()
    {
        // AUDİT TAPINTISI: `ReplyAsync` dörd metod arasında YEGANƏ istisna idi — rədd
        // cavabı ilə birlikdə bütöv thread-i (yəni mesaj GÖVDƏLƏRİNİ) qaytarırdı. İcazə
        // qapısı yazını bloklayır, OXUNU isə buraxırdı: `can_view_internal_requests`
        // olmayan operator daxili şikayətə cavab yazmağa cəhd edib «Denied» alır, amma
        // həmin şikayətin bütün mesajlarını da alırdı.
        var (uc, tickets, _) = Build(SupportChannel.Internal, granted: Array.Empty<Permission>());

        var r = await uc.ReplyAsync(Tenant, Actor, tickets.Id, "cavab mətni burada");

        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
        Assert.Null(r.Thread);
    }

    [Fact]
    public async Task Dord_metodun_hamisi_redd_halinda_EYNI_formadadir()
    {
        // Struktur zəmanət: forma metoddan-metoda dəyişsəydi, çağıran hansı yolun məzmun
        // qaytardığını yadda saxlamalı olardı — və bir gün səhv yadda saxlayardı.
        var (uc, tickets, _) = Build(SupportChannel.Technical, granted: Array.Empty<Permission>());

        var status = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Closed);
        var reply = await uc.ReplyAsync(Tenant, Actor, tickets.Id, "cavab mətni burada");

        Assert.Null(status.Thread);
        Assert.Null(reply.Thread);
    }

    [Fact]
    public async Task Redd_audit_jurnalina_dusur()
    {
        // Uğursuz cəhd də izdir: qapının işlədiyini sonradan sübut etmək üçün jurnalda
        // sətir qalmalıdır, əks halda «kimsə bağlamağa çalışdı» faktı itər.
        var (uc, tickets, audit) = Build(SupportChannel.Technical, granted: Array.Empty<Permission>());

        await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Closed);

        Assert.Contains($"support.status.denied:{tickets.Id}", audit.Written);
    }

    [Fact]
    public async Task Icazesi_olan_aktor_statusu_deyise_bilir()
    {
        // Qapı düzgün yerdədir — müsbət yolu bağlamır.
        var (uc, tickets, _) = Build(
            SupportChannel.Technical, granted: new[] { Permission.CanViewTechnicalSupport });

        var r = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Resolved);

        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Contains(tickets.StatusChanges, s => s.Status == SupportTicketStatus.Resolved);
    }

    // ─────────────────────── qapı KANALA görə seçilir ───────────────────────
    //
    // Uyğunluq cədvəli `RequiredReplyPermission`-dandır — YENİ flag icad edilmir.
    // Aşağıdakı cütlər «düzgün flag buraxır / qonşu flag buraxmır» formasındadır:
    // yalnız birincisi olsaydı, qapı «hər hansı icazə kifayətdir» kimi sınıq qala bilərdi.

    [Theory]
    [InlineData(SupportChannel.Technical, Permission.CanViewTechnicalSupport, true)]
    [InlineData(SupportChannel.Technical, Permission.CanUseBranchChat, false)]
    [InlineData(SupportChannel.Internal, Permission.CanViewInternalRequests, true)]
    [InlineData(SupportChannel.Internal, Permission.CanViewTechnicalSupport, false)]
    [InlineData(SupportChannel.Branch, Permission.CanUseBranchChat, true)]
    [InlineData(SupportChannel.Branch, Permission.CanViewTechnicalSupport, false)]
    public async Task Qapi_kanala_uygun_flagi_teleb_edir(
        SupportChannel channel, Permission held, bool expectAllowed)
    {
        var (uc, tickets, _) = Build(channel, granted: new[] { held });

        var r = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Resolved);

        Assert.Equal(
            expectAllowed ? SupportChatOutcome.Ok : SupportChatOutcome.Denied,
            r.Outcome);
    }

    [Fact]
    public void Status_qapisi_cavab_qapisi_ile_EYNI_menbedendir()
    {
        // Struktur zəmanət: iki uyğunluq cədvəli paralel yaşasaydı, biri dəyişəndə digəri
        // sükutla geridə qalardı — «cavab yaza bilir, amma bağlaya bilmir» kimi mənasız
        // vəziyyət məhz belə yaranır. Tək mənbə `RequiredReplyPermission`-dır.
        Assert.Equal(
            Permission.CanViewTechnicalSupport,
            SupportChatUseCase.RequiredReplyPermission(SupportChannel.Technical));
        Assert.Equal(
            Permission.CanViewInternalRequests,
            SupportChatUseCase.RequiredReplyPermission(SupportChannel.Internal));
        Assert.Equal(
            Permission.CanUseBranchChat,
            SupportChatUseCase.RequiredReplyPermission(SupportChannel.Branch));
    }

    // ─────────────────────────── qapının SIRASI ───────────────────────────

    [Fact]
    public async Task Icazesiz_aktor_biletin_STATUSUNU_da_oxuya_bilmir()
    {
        // Qapı keçid yoxlamasından ƏVVƏL dayanmalıdır. Sonra dayansaydı, icazəsiz aktor
        // `InvalidState` ilə `Denied` arasındakı fərqdən biletin cari statusunu çıxara
        // bilərdi — yəni rədd cavabının ÖZÜ məlumat sızdıran kanal olardı.
        //
        // Bağlı bilet + `Waiting` hədəfi qəsdən QADAĞAN keçiddir: qapı səhv yerdə olsaydı
        // bu çağırış `InvalidState` qaytarardı.
        var (uc, tickets, _) = Build(
            SupportChannel.Technical,
            granted: Array.Empty<Permission>(),
            status: SupportTicketStatus.Closed);

        var r = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Waiting);

        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
    }

    [Fact]
    public async Task Icazesiz_aktor_DEYISIKLIKSIZ_cagirsa_da_redd_olunur()
    {
        // `thread.Status == target` qısa yolu da qapıdan SONRADIR. Əvvəl olsaydı, icazəsiz
        // aktor hədəfi bir-bir sınayıb `Ok` gələn dəyərdən cari statusu tapardı.
        var (uc, tickets, _) = Build(
            SupportChannel.Technical,
            granted: Array.Empty<Permission>(),
            status: SupportTicketStatus.Open);

        var r = await uc.SetStatusAsync(Tenant, Actor, tickets.Id, SupportTicketStatus.Open);

        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
    }

    // ─────────────────────────── infrastruktur ───────────────────────────

    private static (SupportChatUseCase, StubTickets, StubAudit) Build(
        SupportChannel channel,
        Permission[] granted,
        SupportTicketStatus status = SupportTicketStatus.Open)
    {
        var tickets = new StubTickets(channel, status);
        var audit = new StubAudit();
        var uc = new SupportChatUseCase(
            tickets, new StubThrottle(), new StubClock(T0), new StubPerms(granted), audit);
        return (uc, tickets, audit);
    }

    private sealed class StubTickets : ISupportTicketRepository
    {
        public Guid Id { get; } = Guid.NewGuid();
        public List<(Guid TicketId, SupportTicketStatus Status)> StatusChanges { get; } = new();

        private SupportThread _thread;

        public StubTickets(SupportChannel channel, SupportTicketStatus status) =>
            _thread = new SupportThread(Id, "mövzu", status, T0,
                new List<SupportMessage>
                {
                    new(Guid.NewGuid(), Id, "gizli qalmalı olan mesaj gövdəsi", T0,
                        IsFromDeveloper: false),
                },
                channel);

        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult(ticketId == Id ? _thread : null);

        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status,
            DateTimeOffset at, CancellationToken ct = default)
        {
            StatusChanges.Add((ticketId, status));
            _thread = _thread with { Status = status };
            return Task.CompletedTask;
        }

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task<Guid?> FindOpenBranchTicketAsync(Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c,
            bool urgent, DateTimeOffset at, Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task AppendMessageAsync(TenantScope tenantScope, Guid mid, Guid tid, Guid? sender, string body,
            bool fromDev, bool fromTg, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RecordTelegramDeliveryAsync(TenantScope tenantScope, Guid messageId, string reference,
            DateTimeOffset sentAt, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>
    /// Yalnız AÇIQ verilmiş flag-ləri tanıyır — «hamısına icazə» stub-u qapının kanala
    /// görə seçildiyini sübut edə bilməzdi.
    /// </summary>
    private sealed class StubPerms : IPermissionService
    {
        private readonly HashSet<string> _granted;

        public StubPerms(Permission[] granted) =>
            _granted = granted.Select(PermissionCatalog.DbKey).ToHashSet(StringComparer.Ordinal);

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains(permissionKey));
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
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }
}
