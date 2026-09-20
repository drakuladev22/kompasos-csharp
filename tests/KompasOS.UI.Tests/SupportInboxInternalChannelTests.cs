using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.LocalAdapters;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// #F7 — DƏSTƏK QUTUSU: «DAXİLİ» kanalı icazəsiz operatora GÖSTƏRİLMİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> kanal süzgəcinin siyahısı şərtsiz sabit massiv idi və
/// <see cref="SupportChannel.Internal"/>-ı HƏR operatora göstərirdi, halbuki daxili
/// müraciətlər ayrıca <see cref="Permission.CanViewInternalRequests"/> tələb edir (işçinin
/// öz CEO/HR-ına yazdığı şikayət, kadr məsələsi). İcazəsiz operator «Daxili» seçəndə
/// sətirlər müştəri tərəfdə atılırdı və ekran heç bir səbəb göstərmədən «0 müraciət» yazırdı.
/// </para>
///
/// <para>
/// CLAUDE.md qaydası bunu qadağan edir: <b>«Bölməni görmək = icazəyə malik olmaq»</b> —
/// bölmə SÖNÜK halda belə göstərilmir, seçim ÜMUMİYYƏTLƏ siyahıda olmamalıdır.
/// </para>
/// </summary>
public class SupportInboxInternalChannelTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // ─────────────── seçim siyahısı (BİRİNCİ qat) ───────────────

    [Fact]
    public void Icazesiz_operator_DAXILI_secimini_gormur()
    {
        var (vm, _, _) = Build(canSeeInternal: false);

        Assert.DoesNotContain(SupportChannel.Internal, vm.ChannelOptions);
    }

    [Fact]
    public void Icazeli_operator_DAXILI_secimini_gorur()
    {
        // Qapı düzgün yerdədir — icazəsi olanı məhrum etmir.
        var (vm, _, _) = Build(canSeeInternal: true);

        Assert.Contains(SupportChannel.Internal, vm.ChannelOptions);
    }

    [Fact]
    public void Konstruktor_FAIL_CLOSED_qurur()
    {
        // Siyahı `LoadAsync`-dən ƏVVƏL də doğru olmalıdır: ekran bir an üçün göstərilsə,
        // icazəsiz seçim «bir anlıq» görünüb sonra yox olmamalıdır. Əvvəlcə göstərib geri
        // almaq — sızmanın özüdür.
        var (vm, _, _) = Build(canSeeInternal: false);

        // Heç bir yükləmə çağırılmadan, yalnız konstruktordan sonra:
        Assert.DoesNotContain(SupportChannel.Internal, vm.ChannelOptions);
        Assert.Contains(SupportChannel.Technical, vm.ChannelOptions);
        Assert.Contains(SupportChannel.Branch, vm.ChannelOptions);
        Assert.Contains(null, vm.ChannelOptions);
    }

    [Fact]
    public async Task Icaze_SONRADAN_verilse_secim_gelir()
    {
        // İcazə dəsti (`SetOverrides`) login-dən SONRA təyin olunur, VM isə `AddTransient`-dir.
        // Siyahı yalnız konstruktorda qurulsaydı, icazəsi olan operator «Daxili»-ni heç vaxt
        // görməzdi — fail-closed qüsuru əks istiqamətdə.
        var (vm, _, actor) = Build(canSeeInternal: false);
        Assert.DoesNotContain(SupportChannel.Internal, vm.ChannelOptions);

        // `LoadAsync` siyahını CARİ icazə ilə yenidən qurur — məhz bunun üçün orada
        // ikinci `RebuildChannelOptions()` çağırışı var (produksiya kodu test üçün
        // genişləndirilmir; qapı onsuz da real naviqasiya yolundadır).
        actor.CanSeeInternal = true;
        await vm.LoadAsync();

        Assert.Contains(SupportChannel.Internal, vm.ChannelOptions);
    }

    // ─────────────── sətir süzgəci (İKİNCİ qat) ───────────────

    [Fact]
    public void Tanınmayan_kanal_metni_GIZLENIR()
    {
        // AĞ siyahı: «INTERNAL deyilsə göstər» qara siyahısı sahənin məzmunu dəyişən gün
        // (və ya enum-a yeni məxfi kanal əlavə olunanda) sükutla AÇILARDI. Ağ siyahı əks
        // istiqamətdə sınır — tanınmayan mətn gizlənir.
        var visible = Filter(canSeeInternal: false, channelText: "SOME_NEW_SECRET_CHANNEL");

        Assert.Empty(visible);
    }

    [Fact]
    public void Bos_kanal_metni_de_GIZLENIR()
    {
        Assert.Empty(Filter(canSeeInternal: false, channelText: ""));
        Assert.Empty(Filter(canSeeInternal: false, channelText: null));
    }

    [Fact]
    public void DAXILI_setri_icazesiz_operatora_verilmir()
    {
        var visible = Filter(canSeeInternal: false,
            channelText: SupabaseSupportInboxSource.ChannelToDb(SupportChannel.Internal));

        Assert.Empty(visible);
    }

    [Theory]
    [InlineData(SupportChannel.Technical)]
    [InlineData(SupportChannel.Branch)]
    public void Icazesiz_operator_qalan_kanallari_GORUR(SupportChannel channel)
    {
        // Süzgəc həddindən artıq bağlanmamalıdır — qutunun əsas işi dayanardı.
        var visible = Filter(canSeeInternal: false,
            channelText: SupabaseSupportInboxSource.ChannelToDb(channel));

        Assert.Single(visible);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    /// <summary>
    /// Bir sətri qutudan keçirib görünənləri qaytarır — süzgəc yalnız
    /// <c>RefreshAsync</c> yolunda işlədiyi üçün tam yükləmə çağırılır.
    /// </summary>
    private static IReadOnlyList<InboxRowViewModel> Filter(bool canSeeInternal, string? channelText)
    {
        var (vm, source, _) = Build(canSeeInternal);
        source.Rows.Add(new TicketRecord(
            Guid.NewGuid().ToString(), channelText!, "mövzu", "OPEN",
            new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero)));

        vm.LoadAsync().GetAwaiter().GetResult();
        return vm.Rows.ToList();
    }

    private static (SupportInboxViewModel Vm, FakeSource Source, FakeActor Actor) Build(bool canSeeInternal)
    {
        var source = new FakeSource();
        var actor = new FakeActor { CanSeeInternal = canSeeInternal };

        var chat = new SupportChatUseCase(
            new NoopTickets(), new NoopThrottle(), new StaticClock(), new AllowPerms(), new NoopAudit());

        var vm = new SupportInboxViewModel(
            source,
            chat,
            new DeveloperConsoleUseCase(),
            actor,
            NullLogger<SupportInboxViewModel>.Instance);

        return (vm, source, actor);
    }

    private sealed class FakeSource : ISupportInboxSource
    {
        public List<TicketRecord> Rows { get; } = new();

        /// <summary>Sorğuya verilən kanal — «icazəsiz kanal DB-yə soruşulmur» yoxlaması üçün.</summary>
        public SupportChannel? LastChannelAsked { get; private set; }

        public Task<IReadOnlyList<TicketRecord>> ListAsync(
            Guid tenantId, SupportChannel? channel, SupportTicketStatus? status,
            string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
            Guid? storeId = null, CancellationToken ct = default)
        {
            LastChannelAsked = channel;
            return Task.FromResult<IReadOnlyList<TicketRecord>>(Rows.ToList());
        }

        public Task<IReadOnlyList<SupportMessage>> MessagesAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SupportMessage>>(Array.Empty<SupportMessage>());

        public Task AppendReplyAsync(Guid ticketId, Guid actorId, string body, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        public bool CanSeeInternal { get; set; }

        public Guid ActorId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public SystemRole ActorRole { get; set; } = SystemRole.Admin;
        public TenantScope CurrentScope { get; } = TenantScope.Create(Tenant);
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }

        public bool HasPermission(Permission permission) =>
            permission != Permission.CanViewInternalRequests || CanSeeInternal;

        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    private sealed class StaticClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopTickets : ISupportTicketRepository
    {
        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task<Guid?> FindOpenBranchTicketAsync(Guid t, Guid f, Guid to, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c, bool urgent,
            DateTimeOffset at, Guid? from, Guid? to, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult<SupportThread?>(null);
        public Task AppendMessageAsync(TenantScope s, Guid mid, Guid tid, Guid? sender, string body,
            bool fromDev, bool fromTg, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetStatusAsync(TenantScope s, Guid ticketId, SupportTicketStatus status,
            DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task RaiseUrgencyAsync(TenantScope s, Guid ticketId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordTelegramDeliveryAsync(TenantScope s, Guid messageId, string reference,
            DateTimeOffset sentAt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopThrottle : ISupportThrottleRepository
    {
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task RegisterMessageAsync(Guid t, Guid e, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class AllowPerms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
