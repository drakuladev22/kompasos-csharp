using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Support;

/// <summary>
/// FİLİALLAR ARASI SÖHBƏT — sol panel danışıq siyahısı, sağ panel mesaj axını.
///
/// <para>
/// <b>Yenilənmə POLLING ilədir, websocket YOX.</b> Kiosk şəbəkəsində uzunömürlü soket iki
/// problem yaradır: mağaza NAT/firewall-ları onu sükutla qırır (istifadəçi «göndərildi»
/// görür, qarşı tərəf heç nə almır) və yenidənqoşulma məntiqi Python versiyasını qeyri-sabit
/// edən yarış-şərtləri sinfini geri gətirir. Mövcud Telegram inteqrasiyası da eyni səbəbdən
/// polling-dir. Aralıq sabit DEYİL — <c>CHAT_POLL_INTERVAL_SECONDS</c> Root parametridir.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="DispatcherTimer"/>:</b> UI sapında tiklənir, yəni yüklənən siyahını
/// kolleksiyaya yazmaq üçün heç bir marshalling lazım deyil. Adi <c>System.Threading.Timer</c>
/// hovuz sapından tiklərdi və <c>ObservableCollection</c>-a oradan toxunmaq məhz Python
/// versiyasını donduran sinif səhvdir.
/// </para>
/// </summary>
public partial class InterBranchChatViewModel : ObservableObject, IDisposable
{
    /// <summary>Root oxunmasa istifadə olunan aralıq — <c>DefaultLimits</c>-dəki ilə eyni.</summary>
    public const int FallbackPollSeconds = 15;

    private readonly IBranchConversationSource _conversations;
    private readonly SupportChatUseCase _chat;
    private readonly IStoreRepository _stores;
    private readonly ICurrentActorContext _actor;
    private readonly IServerClock _clock;
    private readonly ISystemLimits? _limits;
    private readonly IChatSoundPlayer? _sound;
    private readonly ILogger<InterBranchChatViewModel> _log;

    /// <summary>Səs Root paneldən söndürülübsə <c>false</c> — bax <c>CHAT_NOTIFICATION_SOUND_ENABLED</c>.</summary>
    private bool _soundEnabled = true;

    /// <summary>
    /// Poll-dan ƏVVƏLKİ oxunmamış sayğacları — «yeni mesaj VARMI» sualının yeganə dürüst
    /// cavabı. Sadəcə «sayğac &gt; 0» yoxlasaydıq, ekran açıq qalan hər poll dövründə səs
    /// təkrarlanardı və istifadəçi onu söndürərdi.
    /// </summary>
    private readonly Dictionary<Guid, int> _lastUnread = new();

    private readonly LoadGeneration _listLoads = new();
    private readonly LoadGeneration _messageLoads = new();
    private readonly DispatcherTimer _poll;

    /// <summary>
    /// Poll tiki ilə əl ilə yeniləmənin ÜST-ÜSTƏ düşməsinin qarşısını alır. Onsuz iki
    /// eyni vaxtlı yükləmə siyahını iki dəfə doldurardı.
    /// </summary>
    private bool _polling;

    public ObservableCollection<BranchConversationRow> Conversations { get; } = new();
    public ObservableCollection<BranchMessageRow> Messages { get; } = new();

    /// <summary>«Hansı filialla?» seçicisi — hədəf filiallar.</summary>
    public ObservableCollection<BranchOption> TargetStores { get; } = new();

    /// <summary>
    /// «Hansı filial adından?» seçicisi. Yalnız aktor bir neçə filialı əhatə edəndə
    /// (CEO/Admin) doludur; mağazaya bağlı işçidə tək seçim olur və ekran onu gizlədir.
    /// </summary>
    public ObservableCollection<BranchOption> SourceStores { get; } = new();

    [ObservableProperty] private BranchConversationRow? _selectedConversation;
    [ObservableProperty] private BranchOption? _selectedTargetStore;
    [ObservableProperty] private BranchOption? _selectedSourceStore;
    [ObservableProperty] private string _draft = string.Empty;
    [ObservableProperty] private string _newSubject = string.Empty;
    [ObservableProperty] private bool _isUrgent;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _loadFailed;

    /// <summary>Aktor birdən çox filialı əhatə edirsə mənbə seçicisi göstərilir.</summary>
    public bool ShowsSourcePicker => SourceStores.Count > 1;

    /// <summary>Modul Root paneldən söndürülübsə ekran yalnız arxivi göstərir.</summary>
    [ObservableProperty] private bool _canStartNew = true;

    public InterBranchChatViewModel(
        IBranchConversationSource conversations,
        SupportChatUseCase chat,
        IStoreRepository stores,
        ICurrentActorContext actor,
        IServerClock clock,
        ILogger<InterBranchChatViewModel> log,
        ISystemLimits? limits = null,
        IChatSoundPlayer? sound = null)
    {
        _conversations = conversations;
        _chat = chat;
        _stores = stores;
        _actor = actor;
        _clock = clock;
        _log = log;
        _limits = limits;
        _sound = sound;

        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(FallbackPollSeconds) };
        _poll.Tick += async (_, _) => await PollAsync().ConfigureAwait(true);
    }

    /// <summary>Ekran açılanda: filiallar, danışıqlar, poll aralığı.</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        IsBusy = true;
        LoadFailed = false;
        try
        {
            await LoadStoresAsync().ConfigureAwait(true);
            await LoadConversationsAsync().ConfigureAwait(true);
            await ApplyPollIntervalAsync().ConfigureAwait(true);
            _poll.Start();
        }
        catch (Exception ex)
        {
            // Boş siyahı SƏBƏBSİZ qalmır: istifadəçi «danışıq yoxdur» ilə «yüklənmədi»
            // arasındakı fərqi görməlidir.
            _log.LogWarning(ex, "BRANCH_CHAT_LOAD_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Söhbətlər yüklənmədi");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadStoresAsync()
    {
        var all = await _stores.ListAsync(_actor.CurrentScope, includeInactive: false)
            .ConfigureAwait(true);

        var storeScope = _actor.CurrentStoreScope;
        var mine = all.Where(s => storeScope.StoreIds.Count == 0 || storeScope.StoreIds.Contains(s.Id))
                      .ToList();

        SourceStores.Clear();
        foreach (var s in mine) SourceStores.Add(new BranchOption(s.Id, s.Name, s.Code));
        SelectedSourceStore ??= SourceStores.FirstOrDefault();
        OnPropertyChanged(nameof(ShowsSourcePicker));

        // Hədəf siyahısı mənbədən FƏRQLİ olmalıdır — filial özü ilə danışa bilməz
        // (DB CHECK-i də bunu tələb edir).
        RebuildTargets(all);
    }

    private void RebuildTargets(IReadOnlyList<Core.Interfaces.StoreRecord> all)
    {
        var fromId = SelectedSourceStore?.StoreId;
        var keep = SelectedTargetStore?.StoreId;

        TargetStores.Clear();
        foreach (var s in all.Where(s => s.Id != fromId))
            TargetStores.Add(new BranchOption(s.Id, s.Name, s.Code));

        SelectedTargetStore = TargetStores.FirstOrDefault(o => o.StoreId == keep);
    }

    partial void OnSelectedSourceStoreChanged(BranchOption? value)
    {
        // Mənbə dəyişəndə hədəf siyahısı yenidən qurulur, yoxsa «A → A» seçimi mümkün qalardı.
        _ = RefreshTargetsAsync();
    }

    private async Task RefreshTargetsAsync()
    {
        try
        {
            var all = await _stores.ListAsync(_actor.CurrentScope, includeInactive: false)
                .ConfigureAwait(true);
            RebuildTargets(all);
            await LoadConversationsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "BRANCH_CHAT_TARGETS_REFRESH_FAILED");
        }
    }

    private async Task LoadConversationsAsync()
    {
        var storeId = SelectedSourceStore?.StoreId ?? Guid.Empty;
        if (storeId == Guid.Empty) return;

        var token = _listLoads.Begin();
        var rows = await _conversations
            .ListForStoreAsync(_actor.CurrentScope, storeId)
            .ConfigureAwait(true);
        if (token.IsStale) return;

        var keep = SelectedConversation?.TicketId;
        Conversations.Clear();
        foreach (var c in rows) Conversations.Add(BranchConversationRow.From(c));
        SelectedConversation = Conversations.FirstOrDefault(r => r.TicketId == keep);

        SignalNewMessages();
    }

    /// <summary>
    /// Oxunmamış sayğacı ARTAN söhbətləri işarələyir və (icazə varsa) səs çalır.
    ///
    /// <para>
    /// <b>Artım</b> yoxlanılır, sıfırdan böyüklük yox: açıq qalan ekranda hər poll dövrü
    /// eyni oxunmamış mesajı yenidən «yeni» sayardı — səs dəqiqədə dörd dəfə təkrarlanar,
    /// istifadəçi isə funksiyanı tamamilə söndürərdi.
    /// </para>
    ///
    /// <para>
    /// İLK yükləmədə səs ÇALINMIR: ekranı açan adam onsuz da siyahıya baxır və proqram
    /// açılışında gələn səs «nə oldu?» sualı yaradar.
    /// </para>
    /// </summary>
    private void SignalNewMessages()
    {
        var isFirstLoad = _lastUnread.Count == 0;
        var anyNew = false;

        foreach (var row in Conversations)
        {
            var previous = _lastUnread.TryGetValue(row.TicketId, out var p) ? p : 0;
            if (!isFirstLoad && row.UnreadCount > previous)
            {
                row.HasNewMessage = true;
                anyNew = true;
            }
            _lastUnread[row.TicketId] = row.UnreadCount;
        }

        // Bağlanmış söhbətlərin qeydini saxlamırıq — lüğət sonsuz böyüməməlidir.
        var live = Conversations.Select(c => c.TicketId).ToHashSet();
        foreach (var gone in _lastUnread.Keys.Where(k => !live.Contains(k)).ToList())
            _lastUnread.Remove(gone);

        if (anyNew && _soundEnabled) _sound?.PlayNewMessage();
    }

    partial void OnSelectedConversationChanged(BranchConversationRow? value)
    {
        _ = LoadMessagesAsync();
    }

    private async Task LoadMessagesAsync()
    {
        var row = SelectedConversation;
        if (row is null)
        {
            Messages.Clear();
            return;
        }

        var token = _messageLoads.Begin();
        try
        {
            var msgs = await _conversations
                .MessagesAsync(_actor.CurrentScope, row.TicketId).ConfigureAwait(true);
            if (token.IsStale) return;

            var myStore = SelectedSourceStore?.StoreId ?? Guid.Empty;
            Messages.Clear();
            foreach (var m in msgs) Messages.Add(BranchMessageRow.From(m, myStore));

            // Açılan söhbət OXUNMUŞ sayılır — badge dərhal sıfırlanır.
            var (now, _) = await _clock.NowAsync().ConfigureAwait(true);
            await _conversations.MarkReadAsync(_actor.CurrentScope, row.TicketId, myStore, now)
                .ConfigureAwait(true);
            row.UnreadCount = 0;
            row.HasNewMessage = false;
            _lastUnread[row.TicketId] = 0;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BRANCH_CHAT_MESSAGES_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Mesajlar yüklənmədi");
        }
    }

    /// <summary>Seçilmiş söhbətə cavab yazır (və ya yeni söhbət açır).</summary>
    [RelayCommand]
    public async Task SendAsync()
    {
        var body = Draft?.Trim() ?? string.Empty;
        if (body.Length == 0) return;

        var fromId = SelectedSourceStore?.StoreId ?? Guid.Empty;

        // Söhbət seçilibsə hədəf ONDAN gəlir — seçicidəki dəyər dəyişmiş ola bilər və
        // cavab səhv filiala düşərdi.
        var toId = SelectedConversation?.OtherStoreId ?? SelectedTargetStore?.StoreId ?? Guid.Empty;

        if (fromId == Guid.Empty || toId == Guid.Empty)
        {
            StatusMessage = "Əvvəlcə filial seçin.";
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _chat.SendToBranchAsync(
                _actor.CurrentScope.TenantId, _actor.ActorId, _actor.ActorRole,
                body, fromId, toId,
                subject: SelectedConversation is null ? NewSubject : string.Empty,
                urgent: IsUrgent).ConfigureAwait(true);

            StatusMessage = DescribeOutcome(result.Outcome);
            if (result.Outcome != SupportChatOutcome.Ok) return;

            Draft = string.Empty;
            NewSubject = string.Empty;
            IsUrgent = false;
            await LoadConversationsAsync().ConfigureAwait(true);

            SelectedConversation = Conversations.FirstOrDefault(r => r.TicketId == result.Thread?.TicketId)
                                   ?? SelectedConversation;
            await LoadMessagesAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BRANCH_CHAT_SEND_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Mesaj göndərilmədi");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Hər nəticə üçün AÇIQ səbəb — «heç nə olmadı» ən pis cavabdır: istifadəçi mesajın
    /// getdiyini sanıb gözləyər.
    /// </summary>
    internal static string DescribeOutcome(SupportChatOutcome outcome) => outcome switch
    {
        SupportChatOutcome.Ok => "Göndərildi.",
        SupportChatOutcome.ModuleDisabled => "Filiallar arası danışıq söndürülüb (Root parametri).",
        SupportChatOutcome.RoleNotAllowed => "Sizin rolunuz filiallar arası danışıq başlada bilmir.",
        SupportChatOutcome.Denied => "«Dəstəklə əlaqə» icazəniz yoxdur.",
        SupportChatOutcome.InvalidBranchTarget => "Hədəf filial düzgün deyil (mənbə ilə eyni ola bilməz).",
        SupportChatOutcome.NotMemberOfSourceStore => "Seçilmiş filialın adından yaza bilməzsiniz.",
        SupportChatOutcome.RateLimited => "Çox tez-tez yazırsınız — bir az gözləyin.",
        SupportChatOutcome.InvalidBody => "Mesaj çox qısa və ya çox uzundur.",
        SupportChatOutcome.InvalidSubject => "Mövzu 3–200 simvol olmalıdır.",
        SupportChatOutcome.UntrustedClock => "Server vaxtı təsdiqlənmədi — mesaj göndərilmədi.",
        SupportChatOutcome.NotFound => "Söhbət tapılmadı.",
        SupportChatOutcome.InvalidState => "Bu söhbətin statusu dəyişdirilə bilmir.",
        _ => "Naməlum nəticə.",
    };

    /// <summary>Poll tiki — siyahını və açıq söhbəti yeniləyir.</summary>
    private async Task PollAsync()
    {
        if (_polling || IsBusy) return;
        _polling = true;
        try
        {
            await LoadConversationsAsync().ConfigureAwait(true);
            if (SelectedConversation is not null)
                await LoadMessagesAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Poll xətası ekranı BAĞLAMIR — növbəti tik yenidən cəhd edir.
            _log.LogDebug(ex, "BRANCH_CHAT_POLL_FAILED");
        }
        finally
        {
            _polling = false;
        }
    }

    private async Task ApplyPollIntervalAsync()
    {
        var seconds = FallbackPollSeconds;
        try
        {
            if (_limits is not null)
            {
                var value = await _limits
                    .GetIntAsync(_actor.CurrentScope, SystemLimitKey.ChatPollIntervalSeconds)
                    .ConfigureAwait(true);
                // Sıfır/mənfi aralıq taymeri ya dayandırar, ya da fasiləsiz döngəyə salardı.
                if (value > 0) seconds = value;
            }

            if (_limits is not null)
            {
                CanStartNew = await _limits
                    .GetBoolAsync(_actor.CurrentScope, SystemLimitKey.InterBranchChatEnabled)
                    .ConfigureAwait(true);
                _soundEnabled = await _limits
                    .GetBoolAsync(_actor.CurrentScope, SystemLimitKey.ChatNotificationSoundEnabled)
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "BRANCH_CHAT_LIMITS_FALLBACK");
        }
        _poll.Interval = TimeSpan.FromSeconds(seconds);
    }

    public void Dispose()
    {
        _poll.Stop();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Filial seçicisinin bir sətri.</summary>
public sealed record BranchOption(Guid StoreId, string Name, string Code)
{
    public string Display => string.IsNullOrWhiteSpace(Code) ? Name : $"{Name} ({Code})";
}

/// <summary>Sol paneldəki bir danışıq.</summary>
public partial class BranchConversationRow : ObservableObject
{
    public Guid TicketId { get; init; }
    public Guid OtherStoreId { get; init; }
    public string OtherStoreName { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public SupportTicketStatus Status { get; init; }
    public DateTimeOffset LastMessageAt { get; init; }
    public bool IsUrgent { get; init; }

    /// <summary>Badge. Söhbət açılanda sıfırlanır, ona görə dəyişkəndir.</summary>
    [ObservableProperty] private int _unreadCount;

    /// <summary>
    /// Bu poll dövründə YENİ mesaj gəldi — ekran onu yumşaq animasiya ilə göstərir.
    /// Söhbət açılanda sönür.
    /// </summary>
    [ObservableProperty] private bool _hasNewMessage;

    public bool HasUnread => UnreadCount > 0;

    partial void OnUnreadCountChanged(int value) => OnPropertyChanged(nameof(HasUnread));

    public string LastMessageDisplay => LastMessageAt.ToLocalTime().ToString("dd.MM HH:mm");

    public static BranchConversationRow From(BranchConversation c) => new()
    {
        TicketId = c.TicketId,
        OtherStoreId = c.OtherStoreId,
        OtherStoreName = string.IsNullOrWhiteSpace(c.OtherStoreName) ? "Naməlum filial" : c.OtherStoreName,
        Subject = c.Subject,
        Status = c.Status,
        LastMessageAt = c.LastMessageAt,
        UnreadCount = c.UnreadCount,
        IsUrgent = c.IsUrgent,
    };
}

/// <summary>Sağ paneldəki bir qabarcıq.</summary>
public sealed record BranchMessageRow(
    Guid MessageId,
    string Body,
    string SenderName,
    string SenderStoreName,
    DateTimeOffset CreatedAt,
    bool IsMine,
    bool IsRead,
    /// <summary>Rəng palitrasının açarı — bax <see cref="BranchMessageRow.PaletteIndex"/>.</summary>
    Guid? SenderStoreId = null)
{
    public string TimeDisplay => CreatedAt.ToLocalTime().ToString("dd.MM HH:mm");

    /// <summary>
    /// Qabarcıq rəngi üçün palitra indeksi (0–5) — GÖNDƏRƏNİN FİLİALINDAN deterministik
    /// hesablanır.
    ///
    /// <para>
    /// <b>Niyə id-dən, sıradan DEYİL:</b> siyahıdakı sıraya bağlasaydıq, yeni filial əlavə
    /// olunanda BÜTÜN köhnə söhbətlərin rəngi sürüşərdi və rəng məlumat daşımaqdan çıxardı.
    /// Hash-dən gələn indeks isə filialın ömrü boyu sabitdir.
    /// </para>
    ///
    /// <para>
    /// Filialı bilinməyən mesaj (mərkəzi ofis) 0-a düşür — bu, təsadüf deyil: mərkəz
    /// söhbətdə tək tərəfdir və onu ayrıca ton kimi göstərmək lazım deyil.
    /// </para>
    /// </summary>
    public int PaletteIndex => SenderStoreId is Guid s
        ? (int)((uint)s.GetHashCode() % 6)
        : 0;

    /// <summary>Başlıq: kim yazıb və hansı filialdan.</summary>
    public string HeaderDisplay =>
        string.IsNullOrWhiteSpace(SenderName) ? SenderStoreName : $"{SenderName} · {SenderStoreName}";

    /// <summary>
    /// <paramref name="myStoreId"/> ilə müqayisə qabarcığın hansı tərəfə düzüləcəyini təyin
    /// edir. Göndərənin İD-si ilə deyil, FİLİALI ilə müqayisə olunur: eyni filialın iki
    /// işçisi bir-birinin mesajını «öz tərəfimiz» kimi görməlidir.
    /// </summary>
    public static BranchMessageRow From(BranchChatMessage m, Guid myStoreId) => new(
        MessageId: m.MessageId,
        Body: m.Body,
        SenderName: m.SenderName,
        SenderStoreName: string.IsNullOrWhiteSpace(m.SenderStoreName) ? "Mərkəz" : m.SenderStoreName,
        CreatedAt: m.CreatedAt,
        IsMine: m.SenderStoreId is not null && m.SenderStoreId.Value == myStoreId,
        IsRead: m.ReadAt is not null,
        SenderStoreId: m.SenderStoreId);
}
