using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// FİLİAL SÖHBƏTİ — EKRANIN ÖMRÜ (dayandırılmayan poll döngəsi).
///
/// <para>
/// <b>Nə sınmışdı:</b> ViewModel poll üçün <c>DispatcherTimer</c> saxlayır və
/// <see cref="InterBranchChatViewModel.Dispose"/> yazılmışdı — LAKİN onu çağıran YOX idi.
/// Naviqasiya köhnə view-u dispose etmir (<c>NavigationService</c> sadəcə
/// <c>CurrentView</c>-u əvəzləyir), View və ViewModel isə <c>AddTransient</c>-dir. Nəticədə
/// hər «filial söhbəti» naviqasiyası YENİ, heç vaxt dayanmayan bir poll döngəsi əlavə edirdi:
/// N naviqasiyadan sonra N paralel döngə tiklənir, hər tik bir neçə Postgres gedişi buraxır,
/// bağlantı hovuzu (8) tükənir, nasazlıq isə <c>BRANCH_CHAT_POLL_FAILED</c> sətrində SÜKUTLA
/// udulur. <c>SignOut</c>-dan sonra da işləyirdi — orfan taymer login ekranı açıq ikən
/// sorğu göndərməyə davam edirdi.
/// </para>
///
/// <para>
/// Bu, KompasOS-un Python-dan C#-a köçürülmə SƏBƏBİ olan «dayandırılmayan arxa-fon döngəsi»
/// sinfinin eynisidir (CLAUDE.md), ona görə hər iki yarısı ayrıca kilidlənir:
/// <b>(1)</b> View həqiqətən <c>Dispose</c> çağırır; <b>(2)</b> <c>Dispose</c> təkrar
/// çağırışa və yenidən-qoşulmaya dözür.
/// </para>
/// </summary>
public class InterBranchChatLifetimeTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid StoreB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    // ─────────────── (1) View ÇAĞIRIR — sınığın əsl yeri ───────────────

    [Fact]
    public void View_Unloaded_de_ViewModel_i_baglayir()
    {
        // Qüsur `Dispose`-un İÇİNDƏ deyildi — metod düzgün yazılmışdı və heç bir unit test
        // onu sınıq göstərə bilməzdi. Sınıq ÇAĞIRANIN yoxluğu idi, ona görə qapı məhz
        // code-behind-ın mətninə qoyulur (eyni naxış: MasterChannelExistsInBothLayersTests).
        var code = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Views", "Support", "InterBranchChatView.xaml.cs"),
            Encoding.UTF8);

        Assert.Contains("Unloaded +=", code, StringComparison.Ordinal);
        Assert.Contains("Dispose()", code, StringComparison.Ordinal);
    }

    // ─────────────── (2) Dispose təkrar çağırışa dözür ───────────────

    [Fact]
    public void Ikinci_Dispose_COKMUR()
    {
        // WPF `Unloaded`-i bir neçə dəfə atəşləyə bilər (şablon/tema dəyişikliyi,
        // TabControl-da görünüş keçidi). Qorumasız versiyada ikinci çağırış artıq
        // bağlanmış CancellationTokenSource-a toxunub `ObjectDisposedException` atardı —
        // yəni EKRANI BAĞLAMAQ proqramı çökdürərdi.
        var (vm, _, _) = Build();

        vm.Dispose();

        var second = Record.Exception(() => vm.Dispose());
        Assert.Null(second);
    }

    [Fact]
    public async Task Baglanmis_ekran_YENIDEN_qosula_bilir()
    {
        // «Bir dəfə bağlandı, həmişəlik ölü» seçsəydik, tema dəyişikliyindən sonra ekran
        // heç bir xəta vermədən yenilənməyi dayandırardı — bu layihədə ən qadağan olunan
        // uğursuzluq forması (sükutlu ölüm).
        var (vm, conversations, _) = Build();

        await vm.LoadAsync();
        Assert.Single(vm.Conversations);

        vm.Dispose();
        conversations.Rows.Add(Row(Guid.NewGuid(), "ikinci danışıq"));

        await vm.LoadAsync();

        Assert.Equal(2, vm.Conversations.Count);
        Assert.False(vm.LoadFailed);
    }

    [Fact]
    public async Task Dispose_poll_taymerini_DAYANDIRIR()
    {
        // Sızmanın ÖZÜ budur: taymer aktiv qaldığı müddətdə Dispatcher onu güclü istinadla
        // tutur, `Tick` lambdası isə ViewModel-i tutur — yəni ekran bağlansa da döngə
        // yaşayır və hər tik bir neçə Postgres gedişi buraxır.
        //
        // Yoxlama refleksiyalıdır, çünki taymer qəsdən private-dır və onu ictimai səthə
        // çıxarmaq təkcə test üçün API genişləndirmək olardı. Ölçülən şey isə davranışın
        // ÖZÜDÜR — «bağlandıqdan sonra tiklənmir».
        var (vm, _, _) = Build();
        await vm.LoadAsync();

        var timer = Poll(vm);
        Assert.True(timer.IsEnabled, "Taymer yüklənmədən sonra işləməlidir — test qoşqusu səhvdir.");

        vm.Dispose();

        Assert.False(timer.IsEnabled, "Poll taymeri bağlanmayıb — orfan döngə qalır (sızma geri qayıdıb).");
    }

    // ─────────────── Vendor Root: şirkət seçilməyib ───────────────

    [Fact]
    public async Task Sirket_secilmeyibse_sorgu_GONDERILMIR()
    {
        // Root sentineli `TenantScope.Create` daxilində istisna atardı və istifadəçi
        // izahsız «yüklənmədi» görərdi; poll isə hər 15 saniyədən bir jurnalı doldurardı.
        var (vm, conversations, actor) = Build();
        actor.Acting = TenantScope.Root;

        await vm.LoadAsync();

        Assert.Equal(0, conversations.ListCalls);
    }

    [Fact]
    public async Task Sirket_secilmeyibse_SEBEB_deyilir()
    {
        // Boş siyahı SƏBƏBSİZ qalmır: «danışıq yoxdur» ilə «şirkət seçilməyib» eyni
        // görünsəydi, istifadəçi yoxlanmamış iddia oxuyardı.
        var (vm, _, actor) = Build();
        actor.Acting = TenantScope.Root;

        await vm.LoadAsync();

        Assert.True(vm.LoadFailed);
        Assert.Contains("Şirkət", vm.StatusMessage, StringComparison.Ordinal);
    }

    // ─────────────── Siyahı BİRLƏŞDİRİLİR, yenidən qurulmur ───────────────

    [Fact]
    public async Task Poll_secimi_ITIRMIR()
    {
        // Əvvəl hər tik `Conversations.Clear()` edib yeni nüsxələr qururdu. XAML-də
        // `SelectedItem` iki-yönlü bağlı olduğu üçün `Clear()` seçimi əvvəl `null`-a
        // salırdı — yəni eyni bilet seçili qalsa belə seçim hər 15 saniyədə İKİ dəfə
        // «dəyişir» və hər dəfə əlavə bir mesaj yükləməsi buraxılırdı.
        var (vm, _, _) = Build();
        await vm.LoadAsync();

        var selected = vm.Conversations.First();
        vm.SelectedConversation = selected;

        await vm.LoadAsync();

        // Sətir NÜSXƏ olaraq qalır — yəni seçim də, badge vəziyyəti də sağ çıxır.
        Assert.Same(selected, vm.SelectedConversation);
    }

    [Fact]
    public async Task Artiq_gelmeyen_danisiq_siyahidan_CIXIR()
    {
        // Birləşdirmə «heç nə silmə» demək deyil — server siyahısı mənbədir.
        var (vm, conversations, _) = Build();
        await vm.LoadAsync();
        Assert.Single(vm.Conversations);

        conversations.Rows.Clear();
        await vm.LoadAsync();

        Assert.Empty(vm.Conversations);
    }

    // ─────────────── Panelin TƏK geri oxu (canlı QA 2026-09-28) ───────────────

    [Fact]
    public async Task Launcherin_tek_oxu_evvel_siyahiya_sonra_secime_qaytarir()
    {
        // Əvvəl panel başlığında «Seçimə qayıt», söhbətin içində «Söhbətlərə qayıt» oxu
        // YANAŞI görünürdü. İndi söhbətin öz oxu yoxdur; başlıqdakı ox bir pillə geri gedir.
        var (branch, _, actor) = Build();
        await branch.LoadAsync();
        var launcher = new ChatLauncherViewModel(
            actor, new NoTechnical(), new FakeConversations(),
            technicalFactory: () => throw new InvalidOperationException("texniki tərəf açılmır"),
            branchFactory: () => branch,
            NullLogger<ChatLauncherViewModel>.Instance);

        launcher.OpenBranchCommand.Execute(null);
        Assert.Equal("Seçimə qayıt", launcher.BackToolTip);

        branch.SelectedConversation = branch.Conversations.First();
        Assert.True(launcher.ShowsBack);
        Assert.Equal("Söhbətlərə qayıt", launcher.BackToolTip);

        launcher.BackToChooserCommand.Execute(null);
        Assert.Null(branch.SelectedConversation);
        Assert.Equal(ChatLauncherMode.Branch, launcher.Mode);

        launcher.BackToChooserCommand.Execute(null);
        Assert.Equal(ChatLauncherMode.Chooser, launcher.Mode);
    }

    [Fact]
    public void Kicik_panelde_ikinci_geri_ox_YOXDUR()
    {
        var xaml = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Views", "Support", "BranchChatCompactView.xaml"), Encoding.UTF8);
        Assert.DoesNotContain("BackToListCommand", xaml, StringComparison.Ordinal);
    }

    private sealed class NoTechnical : ITechnicalSupportThreadSource
    {
        public Task<MyTechnicalThread?> GetLatestAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<MyTechnicalThread?>(null);
        public Task<int> CountUnreadRepliesAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(0);
        public Task MarkRepliesReadAsync(TenantScope tenantScope, Guid ticketId, Guid employeeId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private static BranchConversation Row(Guid ticketId, string subject) =>
        new(ticketId, StoreB, "Filial B", subject, SupportTicketStatus.Open,
            new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero), UnreadCount: 0, IsUrgent: false);

    private static (InterBranchChatViewModel Vm, FakeConversations Conversations, FakeActor Actor) Build()
    {
        var conversations = new FakeConversations();
        conversations.Rows.Add(Row(Guid.Parse("cccccccc-0000-0000-0000-000000000003"), "ilk danışıq"));

        var actor = new FakeActor();
        var chat = new SupportChatUseCase(
            new NoopTickets(), new NoopThrottle(), new StaticClock(), new AllowPerms(), new NoopAudit());

        var vm = new InterBranchChatViewModel(
            conversations,
            chat,
            new FakeStores(),
            actor,
            new StaticClock(),
            NullLogger<InterBranchChatViewModel>.Instance);

        return (vm, conversations, actor);
    }

    /// <summary>Private poll taymerini oxuyur — bax <c>Dispose_poll_taymerini_DAYANDIRIR</c>.</summary>
    private static System.Windows.Threading.DispatcherTimer Poll(InterBranchChatViewModel vm)
    {
        var field = typeof(InterBranchChatViewModel)
            .GetField("_poll", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(field);
        return Assert.IsType<System.Windows.Threading.DispatcherTimer>(field!.GetValue(vm));
    }

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private sealed class FakeConversations : IBranchConversationSource
    {
        public List<BranchConversation> Rows { get; } = new();
        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<BranchConversation>> ListForStoreAsync(
            TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            ListCalls++;
            return Task.FromResult<IReadOnlyList<BranchConversation>>(Rows.ToList());
        }

        public Task<IReadOnlyList<BranchChatMessage>> MessagesAsync(
            TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<BranchChatMessage>>(Array.Empty<BranchChatMessage>());
        }

        public Task MarkReadAsync(TenantScope tenantScope, Guid ticketId, Guid readerStoreId,
            DateTimeOffset at, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStores : IStoreRepository
    {
        public Task<IReadOnlyList<StoreRecord>> ListAsync(
            TenantScope s, bool includeInactive = false, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<StoreRecord>>(new[]
            {
                new StoreRecord(StoreA, Tenant, "A1", "Filial A", "Kompas", null, "Asia/Baku", true),
                new StoreRecord(StoreB, Tenant, "B1", "Filial B", "Kompas", null, "Asia/Baku", true),
            });
        }

        public Task<StoreRecord?> GetByIdAsync(TenantScope s, Guid id, CancellationToken ct = default) =>
            Task.FromResult<StoreRecord?>(null);
        public Task<Guid?> FindIdByCodeAsync(TenantScope s, string code, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task InsertAsync(TenantScope s, StoreRecord store, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAsync(TenantScope s, StoreRecord store, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetActiveAsync(TenantScope s, Guid id, bool active, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListTimezonesAsync(TenantScope s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        public Guid ActorId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public SystemRole ActorRole { get; set; } = SystemRole.StoreManager;
        public TenantScope CurrentScope { get; } = TenantScope.Create(Tenant);

        /// <summary>Vendor Root ssenarisi üçün ayrıca yazıla bilir.</summary>
        public TenantScope? Acting { get; set; }
        public TenantScope ActingScope => Acting ?? CurrentScope;

        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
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
