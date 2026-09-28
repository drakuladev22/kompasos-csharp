using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Support;

/// <summary>Söhbət pəncərəsinin hansı tərəfi açıqdır.</summary>
public enum ChatLauncherMode
{
    /// <summary>Seçim: «Texniki dəstək» və ya «Filiallar arası».</summary>
    Chooser = 0,
    Technical = 1,
    Branch = 2,
}

/// <summary>
/// SAĞ-AŞAĞI SÖHBƏT DÜYMƏSİ — texniki dəstək və filiallar arası söhbətin TƏK giriş nöqtəsi.
///
/// <para>
/// <b>Niyə yazıldı (sahib, 2026-09-27):</b> «filiallar arası söhbəti daha statik etmək
/// lazımdır. Bu saytlarda sağ aşağıda olur, support tərzi sadə ikon basanda açılır ... əlavə
/// section olmasın. Bir yerdən həm texniki dəstəyə, həm filiallar arası söhbətə bağlanmalıdır,
/// seçim edərək». Əvvəl filial söhbəti menyuda ayrıca bölmə idi, texniki dəstəyin isə işçi
/// tərəfdə heç bir ekranı yox idi. İndi hər ikisi hər ekrandan əlçatandır və menyu bölməsi
/// silinib.
/// </para>
///
/// <para>
/// <b>Görmək = səlahiyyət:</b> hər tərəf öz flag-i ilə görünür (<c>can_contact_support</c>,
/// <c>can_use_branch_chat</c>); heç biri yoxdursa düymə ümumiyyətlə görünmür. Yalnız biri
/// varsa seçim ekranı atlanır.
/// </para>
///
/// <para>
/// <b>Oxunmamış nişanı və səs pəncərə BAĞLI olanda da işləyir</b> (sahib: «chat qismində də
/// mesaj gələndə səs əlavə et») — ona görə düymənin öz yüngül poll-u var: texniki cavab sayı
/// (tək sorğu) və filial söhbətində oxunmamış say. Filial sayı yalnız TƏK filiala bağlı
/// aktor üçün soruşulur (satıcı, menecer, kamera): şirkət səviyyəli aktor bütün filialların
/// adından yaza bilir və hər tik üçün filial sayı qədər sorğu pooler-in 15 bağlantılıq həddinə
/// yük olardı (CLAUDE.md §7) — o, sayı pəncərəni açanda görür.
/// </para>
///
/// <para>
/// <b>Səs təkrarlanmır:</b> pəncərənin açıq tərəfi öz səsini özü çalır
/// (<see cref="InterBranchChatViewModel"/>, <see cref="TechnicalSupportChatViewModel"/>) —
/// düymə həmin tərəf üçün susur. Qərar <see cref="ShouldRing"/>-dədir (saf funksiya, testlidir).
/// </para>
///
/// <para>
/// <b>Ömür:</b> tək nüsxədir (shell ilə yaşayır); poll yalnız giriş olunmuş və düymə görünən
/// halda işləyir, çıxışda DAYANIR və uçuşdakı sorğu ləğv olunur. Taymer
/// <see cref="DispatcherTimer"/>-dir — bütün yollar UI sapındadır.
/// </para>
/// </summary>
public partial class ChatLauncherViewModel : ObservableObject
{
    private readonly ICurrentActorContext _actor;
    private readonly ITechnicalSupportThreadSource _technical;
    private readonly IBranchConversationSource _branches;
    private readonly Func<TechnicalSupportChatViewModel> _technicalFactory;
    private readonly Func<InterBranchChatViewModel> _branchFactory;
    private readonly INavigationService? _nav;
    private readonly ISystemLimits? _limits;
    private readonly IChatSoundPlayer? _sound;
    private readonly ILogger<ChatLauncherViewModel> _log;
    private readonly DispatcherTimer _poll;

    private CancellationTokenSource _session = new();
    private bool _polling;
    private int? _lastTechnicalUnread;
    private int? _lastBranchUnread;

    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private bool _canUseTechnical;
    [ObservableProperty] private bool _canUseBranch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsBack), nameof(ShowsExpand), nameof(IsChooser))]
    private ChatLauncherMode _mode;

    [ObservableProperty] private bool _isOpen;

    /// <summary>Açıq tərəfin ViewModel-i — XAML-də tipə görə DataTemplate seçilir.</summary>
    [ObservableProperty] private object? _activeChat;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalUnread), nameof(HasUnread))]
    private int _technicalUnread;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalUnread), nameof(HasUnread))]
    private int _branchUnread;

    public int TotalUnread => TechnicalUnread + BranchUnread;
    public bool HasUnread => TotalUnread > 0;
    public bool IsChooser => Mode == ChatLauncherMode.Chooser;
    /// <summary>
    /// TƏK geri ox — iyerarxik: açıq filial söhbəti → söhbət siyahısı → kanal seçimi.
    /// <para>
    /// <b>Niyə (canlı QA 2026-09-28):</b> panelin başlığında «Seçimə qayıt», söhbətin içində isə
    /// «Söhbətlərə qayıt» oxu YANAŞI görünürdü — iki eyni ikon fərqli yerə aparırdı və istifadəçi
    /// hansının nə etdiyini bilmirdi. İndi söhbətin öz oxu yoxdur, başlıqdakı ox bir pillə geri gedir.
    /// </para>
    /// </summary>
    public bool ShowsBack => InBranchConversation
        || (Mode != ChatLauncherMode.Chooser && CanUseTechnical && CanUseBranch);

    public string BackToolTip => InBranchConversation ? "Söhbətlərə qayıt" : "Seçimə qayıt";

    private bool InBranchConversation => ActiveChat is InterBranchChatViewModel { HasSelectedConversation: true };

    partial void OnActiveChatChanged(object? oldValue, object? newValue)
    {
        if (oldValue is System.ComponentModel.INotifyPropertyChanged o) o.PropertyChanged -= OnActiveChatPropertyChanged;
        if (newValue is System.ComponentModel.INotifyPropertyChanged n) n.PropertyChanged += OnActiveChatPropertyChanged;
        OnPropertyChanged(nameof(ShowsBack));
        OnPropertyChanged(nameof(BackToolTip));
    }

    private void OnActiveChatPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InterBranchChatViewModel.HasSelectedConversation)) return;
        OnPropertyChanged(nameof(ShowsBack));
        OnPropertyChanged(nameof(BackToolTip));
    }
    public bool ShowsExpand => Mode == ChatLauncherMode.Branch;

    public string Title => Mode switch
    {
        ChatLauncherMode.Technical => "Texniki dəstək",
        ChatLauncherMode.Branch => "Filiallar arası söhbət",
        _ => "Söhbət",
    };

    public ChatLauncherViewModel(
        ICurrentActorContext actor,
        ITechnicalSupportThreadSource technical,
        IBranchConversationSource branches,
        Func<TechnicalSupportChatViewModel> technicalFactory,
        Func<InterBranchChatViewModel> branchFactory,
        ILogger<ChatLauncherViewModel> log,
        INavigationService? nav = null,
        ISystemLimits? limits = null,
        IChatSoundPlayer? sound = null)
    {
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _technical = technical ?? throw new ArgumentNullException(nameof(technical));
        _branches = branches ?? throw new ArgumentNullException(nameof(branches));
        _technicalFactory = technicalFactory ?? throw new ArgumentNullException(nameof(technicalFactory));
        _branchFactory = branchFactory ?? throw new ArgumentNullException(nameof(branchFactory));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _nav = nav;
        _limits = limits;
        _sound = sound;

        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(InterBranchChatViewModel.FallbackPollSeconds) };
        _poll.Tick += async (_, _) => await PollAsync().ConfigureAwait(true);
        // Çıxış arxa-fon sessiya yoxlamasından da gələ bilər — taymer və bağlamalar yalnız
        // öz dispatcher sapında dəyişdirilir.
        _actor.AuthChanged += (_, _) =>
        {
            if (_poll.Dispatcher.CheckAccess()) ApplyAuthState();
            else _poll.Dispatcher.InvokeAsync(ApplyAuthState);
        };
        ApplyAuthState();
    }

    /// <summary>
    /// Giriş/çıxış/icazə dəyişikliyi. Səlahiyyət itəndə açıq tərəf DƏRHAL bağlanır —
    /// icazəsi geri alınmış adam açıq qalmış söhbətdə yazmağa davam etməməlidir.
    /// </summary>
    private void ApplyAuthState()
    {
        var signedIn = _actor.IsAuthenticated && !_actor.ActingScope.IsRoot;
        CanUseTechnical = signedIn && _actor.HasPermission(Permission.CanContactSupport);
        CanUseBranch = signedIn && _actor.HasPermission(Permission.CanUseBranchChat);
        IsAvailable = CanUseTechnical || CanUseBranch;
        OnPropertyChanged(nameof(ShowsBack));

        // Yeni sessiya — köhnə aktorun sayğacları «yeni» sayılmasın.
        _session.Cancel();
        _session.Dispose();
        _session = new CancellationTokenSource();
        _lastTechnicalUnread = null;
        _lastBranchUnread = null;
        TechnicalUnread = 0;
        BranchUnread = 0;

        if (!IsAvailable)
        {
            _poll.Stop();
            Close();
            return;
        }

        if ((Mode == ChatLauncherMode.Technical && !CanUseTechnical) ||
            (Mode == ChatLauncherMode.Branch && !CanUseBranch))
            Close();

        _ = StartPollingAsync();
    }

    private async Task StartPollingAsync()
    {
        var scope = _actor.ActingScope;
        var ct = _session.Token;
        try
        {
            if (_limits is not null)
            {
                var seconds = await _limits.GetIntAsync(scope, SystemLimitKey.ChatPollIntervalSeconds, ct)
                    .ConfigureAwait(true);
                if (seconds > 0) _poll.Interval = TimeSpan.FromSeconds(seconds);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "CHAT_LAUNCHER_LIMITS_FALLBACK");
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await PollAsync().ConfigureAwait(true);
        if (!ct.IsCancellationRequested && IsAvailable) _poll.Start();
    }

    [RelayCommand]
    private void Toggle()
    {
        if (IsOpen) { Close(); return; }
        if (!IsAvailable) return;
        IsOpen = true;
        // Tək tərəf varsa seçim ekranı mənasızdır.
        if (CanUseTechnical && !CanUseBranch) OpenTechnical();
        else if (CanUseBranch && !CanUseTechnical) OpenBranch();
        else if (ActiveChat is null) Mode = ChatLauncherMode.Chooser;
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        // Açıq tərəfin view-u ağacdan çıxır → Unloaded → ViewModel poll-u dayanır.
        ActiveChat = null;
        Mode = ChatLauncherMode.Chooser;
    }

    [RelayCommand]
    private void OpenTechnical()
    {
        if (!CanUseTechnical) return;
        Mode = ChatLauncherMode.Technical;
        ActiveChat = _technicalFactory();
        TechnicalUnread = 0;
    }

    [RelayCommand]
    private void OpenBranch()
    {
        if (!CanUseBranch) return;
        Mode = ChatLauncherMode.Branch;
        ActiveChat = _branchFactory();
        // Nişan dərhal sönür (texniki tərəflə eyni) — əks halda açıq söhbətin üstündə köhnə
        // sayı növbəti poll tikinə qədər qalırdı (canlı QA, 2026-09-27).
        BranchUnread = 0;
    }

    [RelayCommand]
    private void BackToChooser()
    {
        // Bir pillə: açıq söhbətdən əvvəl siyahıya, sonra seçimə.
        if (ActiveChat is InterBranchChatViewModel { HasSelectedConversation: true } branch)
        {
            branch.BackToListCommand.Execute(null);
            return;
        }
        ActiveChat = null;
        Mode = ChatLauncherMode.Chooser;
    }

    /// <summary>
    /// Filial söhbətini tam ekranda açır — bir neçə filialın adından yazan şirkət
    /// səviyyəli istifadəçi üçün iki panelli görünüş daha rahatdır. Marşrut menyuda yoxdur,
    /// yeganə girişi budur.
    /// </summary>
    [RelayCommand]
    private void ExpandBranch()
    {
        if (!CanUseBranch || _nav is null) return;
        Close();
        _nav.NavigateTo("branch-chat");
    }

    private async Task PollAsync()
    {
        if (_polling || !IsAvailable) return;
        var scope = _actor.ActingScope;
        if (scope.IsRoot) return;

        var ct = _session.Token;
        _polling = true;
        try
        {
            var technical = CanUseTechnical
                ? await _technical.CountUnreadRepliesAsync(scope, _actor.ActorId, ct).ConfigureAwait(true)
                : 0;

            var branch = 0;
            var stores = _actor.CurrentStoreScope.StoreIds;
            if (CanUseBranch && stores.Count == 1)
            {
                var rows = await _branches.ListForStoreAsync(scope, stores.First(), ct).ConfigureAwait(true);
                branch = rows.Sum(r => r.UnreadCount);
            }
            if (ct.IsCancellationRequested) return;

            var openMode = IsOpen ? Mode : (ChatLauncherMode?)null;
            if (ShouldRing(_lastTechnicalUnread, technical, _lastBranchUnread, branch, openMode))
                await RingAsync(scope, ct).ConfigureAwait(true);

            _lastTechnicalUnread = technical;
            _lastBranchUnread = branch;
            // Açıq tərəfin sayğacı göstərilmir — istifadəçi o yazışmaya onsuz da baxır.
            TechnicalUnread = openMode == ChatLauncherMode.Technical ? 0 : technical;
            BranchUnread = openMode == ChatLauncherMode.Branch ? 0 : branch;
        }
        catch (OperationCanceledException)
        {
            // Çıxış edildi — sessiya ləğv olundu.
        }
        catch (Exception ex)
        {
            // Nişan bəzəkdir — oxunmasa söhbət işləməyə davam edir, növbəti tik təkrar cəhd edir.
            _log.LogDebug(ex, "CHAT_LAUNCHER_POLL_FAILED");
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>
    /// Səs çalınmalıdırmı. İlk müşahidə (<c>null</c> əvvəlki) səssizdir — proqram açılanda
    /// köhnə oxunmamışlar üçün səs «yeni bir şey var» mənasını itirərdi. Açıq tərəf üçün
    /// düymə susur: o tərəfin ViewModel-i səsi özü çalır.
    /// </summary>
    internal static bool ShouldRing(
        int? previousTechnical, int technical, int? previousBranch, int branch, ChatLauncherMode? openMode)
    {
        var technicalNew = previousTechnical is int pt && technical > pt && openMode != ChatLauncherMode.Technical;
        var branchNew = previousBranch is int pb && branch > pb && openMode != ChatLauncherMode.Branch;
        return technicalNew || branchNew;
    }

    private async Task RingAsync(TenantScope scope, CancellationToken ct)
    {
        if (_sound is null) return;
        var enabled = true;
        if (_limits is not null)
        {
            try
            {
                enabled = await _limits.GetBoolAsync(scope, SystemLimitKey.ChatNotificationSoundEnabled, ct)
                    .ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogDebug(ex, "CHAT_LAUNCHER_SOUND_FLAG_FALLBACK");
            }
        }
        if (enabled) _sound.PlayNewMessage();
    }
}
