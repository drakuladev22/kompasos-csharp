using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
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
///
/// <para>
/// <b>ÖMÜR — bu ekranın ən bahalı səhvi burada idi.</b> Taymer ilk versiyada heç vaxt
/// dayandırılmırdı: <see cref="Dispose"/> yazılmışdı, lakin onu çağıran YOX idi (view
/// code-behind-da <c>Unloaded</c> qoşqusu yox idi, naviqasiya köhnə view-u dispose etmir,
/// View+ViewModel isə <c>AddTransient</c>-dir). Nəticədə hər naviqasiya YENİ taymer əlavə
/// edir, heç biri dayanmır və <c>SignOut</c>-dan sonra belə orfan taymerlər uydurma scope
/// ilə DB-yə sorğu göndərməyə davam edirdi — KompasOS-un C#-a köçürülmə SƏBƏBİ olan
/// arxa-fon döngəsi sinfinin eynisi. İndi <c>InterBranchChatView</c> <c>Unloaded</c>-də
/// <see cref="Dispose"/> çağırır; <see cref="Dispose"/> isə həm TƏKRAR çağırışa, həm də
/// sonrakı yenidən-qoşulmaya dözür (bax həmin metodun şərhi).
/// </para>
///
/// <para>
/// <b>Şirkət konteksti <see cref="ICurrentActorContext.ActingScope"/>-dandır</b>, sessiyanın
/// öz <c>CurrentScope</c>-u deyil: vendor Root sessiyasında <c>CurrentScope</c> cross-tenant
/// Root qalır və başlıqdan seçilmiş şirkəti görməzdən gələrdi (söhbət BAŞQA şirkətin
/// filialları ilə qurulardı), şirkət seçilməyəndə isə Root sentineli adi tenant kimi
/// işlənib istisna atardı. Layihədəki onlarla ViewModel-in konvensiyası budur.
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

    /// <summary>
    /// Mesaj yükləməsi hazırda UÇUŞDADIR — bax <see cref="RequestMessagesAsync"/>.
    /// </summary>
    private bool _messageLoadRunning;

    /// <summary>
    /// Uçuşdakı mesaj yükləməsi bitəndən sonra BİR dəfə də təkrarlanmalıdır (yeni seçim
    /// və ya yeni poll tiki gəldi) — bax <see cref="RequestMessagesAsync"/>.
    /// </summary>
    private bool _messageLoadRequested;

    /// <summary>
    /// Filial seçiciləri PROQRAMLA yenidən qurulur — həmin anda gələn seçim hadisələri
    /// istifadəçi seçimi DEYİL və şəbəkə gedişi doğurmamalıdır.
    /// </summary>
    private bool _rebuildingStores;

    /// <summary>
    /// Ekranın CARİ qoşulmasına aid ləğv mənbəyi: <see cref="Dispose"/> onu ləğv edir və
    /// uçuşdakı sorğular (o cümlədən <c>MarkReadAsync</c> YAZISI) dərhal dayanır. Onsuz
    /// ekran bağlandıqdan sonra da bir-iki sorğu artıq etibarsız scope ilə gedərdi.
    /// </summary>
    private CancellationTokenSource _lifetime = new();

    /// <summary>Bu qoşulma üçün <see cref="Dispose"/> artıq çağırılıb.</summary>
    private bool _disposed;

    /// <summary>
    /// Cari qoşulmanın ləğv nişanı.
    ///
    /// <para>
    /// <b>Niyə xassə, niyə birbaşa <c>_lifetime.Token</c> deyil:</b> <see cref="Dispose"/>
    /// mənbəni həm ləğv edir, həm bağlayır; bağlanmış mənbədən <c>Token</c> oxumaq
    /// <c>ObjectDisposedException</c> atardı və təmizlənmə yolunu ÇÖKMƏYƏ çevirərdi
    /// (WPF söküntü zamanı seçim hadisələri hələ atəşlənə bilir). Burada isə artıq-ləğv
    /// olunmuş nişan qaytarılır: çağıran normal «ləğv olundu» yolu ilə gedir.
    /// </para>
    ///
    /// <para>
    /// Bayraq kilidsiz oxunur, çünki bu ViewModel-in BÜTÜN yolları UI dispatcher sapındadır
    /// (<see cref="DispatcherTimer"/> tiki, <c>Loaded</c>/<c>Unloaded</c> hadisələri və
    /// <c>ConfigureAwait(true)</c> davamları) — yoxlama ilə istifadə arasına başqa sap
    /// girə bilmir.
    /// </para>
    /// </summary>
    private CancellationToken LifetimeToken =>
        _disposed ? new CancellationToken(canceled: true) : _lifetime.Token;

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
        // View ağaca YENİDƏN qoşula bilər (tema/şablon dəyişikliyi WPF-də `Unloaded` +
        // `Loaded` cütü doğurur) və aradakı `Unloaded` bizi bağlamış olur. Bağlı vəziyyətdə
        // qalsaydıq ekran heç bir xəta vermədən ÖLÜ görünərdi — sükutlu ölüm boş ekrandan
        // pisdir. Ona görə hər qoşulmada ömür mənbəyi yenidən qurulur.
        Rearm();

        // Şirkət konteksti operasiyanın ƏVVƏLİNDƏ bir dəfə oxunur və bütün await-lərə
        // ötürülür: bir yükləmə heç vaxt iki şirkətin məlumatını qarışdırmır.
        var scope = _actor.ActingScope;

        if (scope.IsRoot)
        {
            // VENDOR ROOT, ŞİRKƏT SEÇİLMƏYİB. Cross-tenant söhbət siyahısı MƏNASIZDIR
            // (hansı filialın hansı filialla danışdığı şirkətdən kənarda oxunmur), sorğu
            // isə Root sentineli ilə `TenantScope.Create` daxilində istisna atardı və
            // istifadəçi izahsız «yüklənmədi» görərdi.
            _poll.Stop();
            Conversations.Clear();
            Messages.Clear();
            SourceStores.Clear();
            TargetStores.Clear();
            _lastUnread.Clear();
            OnPropertyChanged(nameof(ShowsSourcePicker));

            // `LoadFailed` QƏSDƏN qaldırılır: bu, xəta deyil, amma siyahının BOŞ olduğu
            // da TƏSDİQLƏNMƏYİB. Onsuz boş-vəziyyət kartı «Söhbət yoxdur» iddiasını irəli
            // sürərdi — yoxlanmamış iddia isə səbəbi yazılmış boşluqdan təhlükəlidir.
            LoadFailed = true;
            StatusMessage = "Filiallar arası söhbət hər şirkət üçün ayrıdır — " +
                            "yuxarıdakı «Şirkət» seçicisindən şirkəti seçin.";
            return;
        }

        IsBusy = true;
        LoadFailed = false;
        try
        {
            var ct = LifetimeToken;
            await LoadStoresAsync(scope, ct).ConfigureAwait(true);
            await LoadConversationsAsync().ConfigureAwait(true);
            await ApplyPollIntervalAsync(scope, ct).ConfigureAwait(true);
            _poll.Start();
        }
        catch (OperationCanceledException)
        {
            // Ekran yükləmə yarımçıq ikən bağlandı — göstəriləcək adam qalmayıb.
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

    private async Task LoadStoresAsync(TenantScope scope, CancellationToken ct)
    {
        var all = await _stores.ListAsync(scope, includeInactive: false, ct)
            .ConfigureAwait(true);

        var storeScope = _actor.CurrentStoreScope;
        var mine = all.Where(s => storeScope.StoreIds.Count == 0 || storeScope.StoreIds.Contains(s.Id))
                      .ToList();

        // Seçicinin yenidən qurulması `SelectedSourceStore`-u əvvəl `null`-a, sonra ilk
        // elementə çəkir — HƏR ikisi hadisə atəşləyir, amma heç biri istifadəçi seçimi
        // deyil. Bayraq olmasaydı ekranın hər açılışı iki ƏLAVƏ filial+danışıq sorğusu
        // buraxardı.
        _rebuildingStores = true;
        try
        {
            SourceStores.Clear();
            foreach (var s in mine) SourceStores.Add(new BranchOption(s.Id, s.Name, s.Code));
            SelectedSourceStore ??= SourceStores.FirstOrDefault();
        }
        finally
        {
            _rebuildingStores = false;
        }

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
        // Siyahının ÖZÜ yenidən qurulur — bu hadisə istifadəçidən gəlmir.
        if (_rebuildingStores) return;

        // Mənbə dəyişəndə hədəf siyahısı yenidən qurulur, yoxsa «A → A» seçimi mümkün qalardı.
        _ = RefreshTargetsAsync();
    }

    private async Task RefreshTargetsAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot || _disposed) return;

        try
        {
            var all = await _stores.ListAsync(scope, includeInactive: false, LifetimeToken)
                .ConfigureAwait(true);
            RebuildTargets(all);
            await LoadConversationsAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Ekran bağlandı.
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "BRANCH_CHAT_TARGETS_REFRESH_FAILED");
        }
    }

    /// <summary>
    /// Sol paneldəki danışıq siyahısını yeniləyir.
    ///
    /// <para>
    /// Scope BURADA oxunur (çağıranın ötürdüyü deyil), çünki metod həm poll tikindən, həm
    /// seçici hadisəsindən çağırılır — onların heç birində ambient şirkət konteksti yoxdur.
    /// </para>
    /// </summary>
    private async Task LoadConversationsAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot || _disposed) return;

        var storeId = SelectedSourceStore?.StoreId ?? Guid.Empty;
        if (storeId == Guid.Empty) return;

        var token = _listLoads.Begin();
        var rows = await _conversations
            .ListForStoreAsync(scope, storeId, LifetimeToken)
            .ConfigureAwait(true);
        if (token.IsStale) return;

        MergeConversations(rows);
        SignalNewMessages();
    }

    /// <summary>
    /// Gələn siyahını MÖVCUD sətirlərin üzərinə köçürür — kolleksiya təmizlənib yenidən
    /// doldurulmur.
    ///
    /// <para>
    /// <b>Nə sınmışdı.</b> Əvvəl hər poll tiki <c>Conversations.Clear()</c> edib
    /// <c>BranchConversationRow.From(...)</c> ilə YENİ nüsxələr qururdu. XAML-də
    /// <c>SelectedItem</c> iki-yönlü bağlı olduğu üçün <c>Clear()</c> seçimi əvvəlcə
    /// <c>null</c>-a salır, sonra yeni nüsxə təyin olunurdu — yəni eyni bilet seçili qalsa
    /// belə <c>SelectedConversation</c> hər 15 saniyədə İKİ dəfə «dəyişirdi» və hər dəfə
    /// <c>OnSelectedConversationChanged</c> əlavə bir mesaj yükləməsi buraxırdı. Nəticə:
    /// tikdə bir yerinə iki-üç şəbəkə gedişi, siyahının sıçraması, sürüşdürmə mövqeyinin
    /// itməsi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə bərabərlik (record / <c>Equals</c> override) seçilmədi.</b> Sətrə bilet üzrə
    /// dəyər bərabərliyi versəydik də <c>Clear()</c> → <c>null</c> keçidi qalırdı: <c>null</c>
    /// ilə sətir İSTƏNİLƏN müqayisədə fərqlidir, deməli hadisə yenə atəşlənərdi — yəni
    /// bərabərlik simptomun yalnız yarısını örtür. Üstəlik dəyişkən (observable) obyektə
    /// kimlik-bərabərliyi vermək <c>ObservableCollection.IndexOf/Remove</c> semantikasını
    /// pozar və <c>[ObservableProperty]</c>-nin bərabərlik yoxlaması HƏQİQİ dəyişikliyi
    /// də udardı. Kök səbəb isə elə kolleksiyanın yenidən qurulmasıdır — o aradan qaldırılır.
    /// </para>
    ///
    /// <para>
    /// Sıra SERVERİNKİDİR (son mesaja görə azalan) — mövcud sətirlər <c>Move</c> ilə yerini
    /// dəyişir, nüsxə isə qalır, ona görə seçim və badge vəziyyəti sağ çıxır.
    /// </para>
    /// </summary>
    private void MergeConversations(IReadOnlyList<BranchConversation> rows)
    {
        // 1) Artıq gəlməyən sətirləri çıxar. Sondan gedilir ki, indekslər sürüşməsin.
        //    Seçilmiş sətir çıxarılsa `SelectedConversation` özü `null` olur və mesaj
        //    paneli təmizlənir — bu, DOĞRU davranışdır (danışıq artıq siyahıda yoxdur).
        var incomingIds = new HashSet<Guid>();
        foreach (var c in rows) incomingIds.Add(c.TicketId);
        for (var i = Conversations.Count - 1; i >= 0; i--)
        {
            if (!incomingIds.Contains(Conversations[i].TicketId)) Conversations.RemoveAt(i);
        }

        // 2) Gələn sıra ilə addım-addım: mövcud sətri YENİLƏ və yerinə çək, yenisini əlavə et.
        for (var target = 0; target < rows.Count; target++)
        {
            var incoming = rows[target];
            var existing = IndexOfTicket(incoming.TicketId);
            if (existing < 0)
            {
                Conversations.Insert(target, BranchConversationRow.From(incoming));
                continue;
            }

            Conversations[existing].Apply(incoming);
            if (existing != target) Conversations.Move(existing, target);
        }
    }

    private int IndexOfTicket(Guid ticketId)
    {
        for (var i = 0; i < Conversations.Count; i++)
        {
            if (Conversations[i].TicketId == ticketId) return i;
        }
        return -1;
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
    ///
    /// <para>
    /// <see cref="BranchConversationRow.HasNewMessage"/> bayrağı söhbət AÇILANA qədər
    /// qalır. Əvvəl sətirlər hər tikdə yenidən qurulduğu üçün bayraq 15 saniyədən bir
    /// sükutla sıfırlanırdı — sənədləşdirilmiş davranış isə elə «söhbət açılanda sönür»
    /// idi; indi kod həmin vədə uyğundur.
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

    /// <summary>
    /// Söhbət açıqdır — sağ-aşağı düymənin DAR görünüşü bununla «siyahı» və «yazışma»
    /// halları arasında keçir (iki paneli yan-yana sığdırmağa yer yoxdur).
    /// </summary>
    public bool HasSelectedConversation => SelectedConversation is not null;

    /// <summary>Dar görünüşdə siyahıya qayıdış. Seçim sıfırlananda mesaj paneli təmizlənir.</summary>
    [RelayCommand]
    private void BackToList() => SelectedConversation = null;

    partial void OnSelectedConversationChanged(BranchConversationRow? value)
    {
        OnPropertyChanged(nameof(HasSelectedConversation));
        // Hadisə handler-i `async` ola bilmədiyi üçün çağırış atəşlə-unutdur, LAKİN
        // `RequestMessagesAsync` özü həm BİRLƏŞDİRİCİ (eyni anda bir gediş), həm də
        // istisna udmayan deyil-istisna buraxmayan yoldur: `LoadMessagesAsync` öz
        // xətasını özü tutur, ona görə burada müşahidə olunmamış `Task` yaranmır.
        _ = RequestMessagesAsync();
    }

    /// <summary>
    /// Mesaj yükləməsini İSTƏYİR — birbaşa icra etmir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> seçim hadisəsindən gələn atəşlə-unut yükləmə <c>_polling</c>
    /// qapısından KƏNARDA idi, yəni yavaş şəbəkədə tiklər üst-üstə düşəndə yükləmələr
    /// yığılırdı (hər biri öz DB gedişi ilə, hovuz tavanı isə 8-dir).
    /// </para>
    ///
    /// <para>
    /// <b>Həll — yığmaq yox, BİRLƏŞDİRMƏK:</b> uçuşda yükləmə varsa yalnız bayraq qoyulur
    /// və cari yükləmə bitəndən sonra BİR dəfə təkrarlanır. Beləliklə eyni anda həmişə bir
    /// şəbəkə gedişi olur, ən son seçim isə hökmən yüklənir. Sadəcə «uçuşdadırsa buraxma»
    /// demək OLMAZDI: istifadəçi poll gedərkən başqa söhbətə keçsəydi sağ panel sükutla
    /// ƏVVƏLKİ söhbətin mesajlarını göstərərdi — səhv məzmun boş panelden pisdir.
    /// </para>
    ///
    /// <para>
    /// Bayraqlar kilidsizdir: bütün yollar UI dispatcher sapındadır (bax
    /// <see cref="LifetimeToken"/> şərhi).
    /// </para>
    /// </summary>
    private async Task RequestMessagesAsync()
    {
        _messageLoadRequested = true;
        if (_messageLoadRunning) return;

        _messageLoadRunning = true;
        try
        {
            while (_messageLoadRequested && !_disposed)
            {
                _messageLoadRequested = false;
                await LoadMessagesAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            _messageLoadRunning = false;
        }
    }

    private async Task LoadMessagesAsync()
    {
        var row = SelectedConversation;
        if (row is null)
        {
            Messages.Clear();
            return;
        }

        var scope = _actor.ActingScope;
        if (scope.IsRoot || _disposed) return;

        var ct = LifetimeToken;
        var token = _messageLoads.Begin();
        try
        {
            var msgs = await _conversations
                .MessagesAsync(scope, row.TicketId, ct).ConfigureAwait(true);
            if (token.IsStale) return;

            var myStore = SelectedSourceStore?.StoreId ?? Guid.Empty;
            Messages.Clear();
            foreach (var m in msgs) Messages.Add(BranchMessageRow.From(m, myStore));

            // Açılan söhbət OXUNMUŞ sayılır — badge dərhal sıfırlanır.
            var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(true);
            await _conversations.MarkReadAsync(scope, row.TicketId, myStore, now, ct)
                .ConfigureAwait(true);
            row.UnreadCount = 0;
            row.HasNewMessage = false;
            _lastUnread[row.TicketId] = 0;
        }
        catch (OperationCanceledException)
        {
            // Ekran bağlandı — `MarkRead` YAZISI da qəsdən dayanır: bağlanmış ekran
            // adından «oxudum» yazmaq yanlış faktdır.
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

        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            // Ekran onsuz da Root sessiyada bağlıdır; bu qapı İKİNCİ qatdır — göndərmə
            // yolu heç vaxt Root sentinelini tenant kimi domenə ötürməməlidir.
            StatusMessage = "Əvvəlcə yuxarıdakı «Şirkət» seçicisindən şirkəti seçin.";
            return;
        }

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
        // Əvvəlki «Göndərildi.» yeni göndərişin nəticəsi kimi oxunmasın (canlı QA, 2026-09-27).
        StatusMessage = "Göndərilir…";

        // ÖZ MESAJI GÖNDƏRİŞİ GÖZLƏMƏDƏN görünür. Canlı ölçü: 2026-09-27 göndəriş + yükləmə
        // ~6 s; 2026-09-28 real hesabla 6–10 s (baza Sinqapurda, göndəriş ~10 ardıcıl gediş-
        // gəlişdir). Əvvəlki düzəliş sətri serverin cavabından SONRA əlavə edirdi — gecikmə
        // olduğu kimi qalırdı, mətn isə qutuda dururdu və istifadəçi təkrar basardı. İndi sətir
        // «göndərilir…» ilə dərhal düşür; uğursuzluqda geri çəkilir və mətn qutuya qayıdır.
        // YENİ söhbətdə (seçilmiş söhbət yoxdur) göstəriləcək yazışma hələ yoxdur — orada
        // mətn qutuda qalır və uğurdan sonra təmizlənir. Vaxt yalnız GÖSTƏRİŞ üçündür.
        var replyingTo = SelectedConversation;
        BranchMessageRow? pending = null;
        if (replyingTo is not null)
        {
            pending = new BranchMessageRow(
                Guid.NewGuid(), body, _actor.ActorDisplayName,
                SelectedSourceStore?.Name ?? string.Empty, DateTimeOffset.UtcNow,
                IsMine: true, IsRead: false, SenderStoreId: fromId, IsPending: true);
            Messages.Add(pending);
            Draft = string.Empty;
        }

        try
        {
            var result = await _chat.SendToBranchAsync(
                scope.TenantId, _actor.ActorId, _actor.ActorRole,
                body, fromId, toId,
                subject: replyingTo is null ? NewSubject : string.Empty,
                urgent: IsUrgent,
                ct: LifetimeToken).ConfigureAwait(true);

            StatusMessage = DescribeOutcome(result.Outcome);
            if (result.Outcome != SupportChatOutcome.Ok)
            {
                Retract(pending, body);
                return;
            }

            // Cavabda qutu göndərişdən ƏVVƏL təmizlənib — indi yenidən təmizləsək, istifadəçinin
            // gözləmə vaxtı yazdığı növbəti mesaj silinərdi.
            if (replyingTo is null) Draft = string.Empty;
            NewSubject = string.Empty;
            IsUrgent = false;
            await LoadConversationsAsync().ConfigureAwait(true);

            var before = SelectedConversation;
            SelectedConversation = Conversations.FirstOrDefault(r => r.TicketId == result.Thread?.TicketId)
                                   ?? SelectedConversation;

            // Seçim DƏYİŞİBSƏ (yeni söhbət açıldı) yükləməni artıq seçim hadisəsi növbəyə
            // qoyub — burada təkrar istəsəydik eyni mesaj siyahısı İKİ dəfə çəkilərdi.
            // Dəyişməyibsə (mövcud söhbətə cavab yazıldı) hadisə atəşlənmir, ona görə
            // yükləmə AÇIQ istənilir: əks halda istifadəçi öz göndərdiyi mesajı növbəti
            // poll tikinə qədər görməzdi.
            if (ReferenceEquals(before, SelectedConversation))
                await RequestMessagesAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Ekran bağlandı.
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BRANCH_CHAT_SEND_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Mesaj göndərilmədi");
            Retract(pending, body);
        }
        finally
        {
            IsBusy = false;
        }

        // Göndərilməyən cavabın müvəqqəti sətrini çıxarır və mətni qutuya qaytarır. Mətn YALNIZ
        // eyni söhbət hələ açıqdırsa qayıdır — istifadəçi başqa söhbətə keçibsə, qutudakı mətn
        // oradan göndərilərdi (səhv filiala). Yeni mətn yazılmağa başlanıbsa üstünə yazılmır.
        void Retract(BranchMessageRow? row, string text)
        {
            if (row is null) return;
            Messages.Remove(row);
            if (string.IsNullOrEmpty(Draft) && ReferenceEquals(SelectedConversation, replyingTo)) Draft = text;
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
        if (_disposed || _polling || IsBusy) return;

        // Vendor şirkət seçimini ləğv edibsə poll DAYANIR: Root sentineli ilə sorğu
        // göndərmək istisna atardı və hər 15 saniyədən bir jurnala düşərdi.
        if (_actor.ActingScope.IsRoot)
        {
            _poll.Stop();
            return;
        }

        _polling = true;
        try
        {
            await LoadConversationsAsync().ConfigureAwait(true);
            if (SelectedConversation is not null)
                await RequestMessagesAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Ekran bağlandı — taymer onsuz da dayandırılıb.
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

    private async Task ApplyPollIntervalAsync(TenantScope scope, CancellationToken ct)
    {
        var seconds = FallbackPollSeconds;
        try
        {
            if (_limits is not null)
            {
                var value = await _limits
                    .GetIntAsync(scope, SystemLimitKey.ChatPollIntervalSeconds, ct)
                    .ConfigureAwait(true);
                // Sıfır/mənfi aralıq taymeri ya dayandırar, ya da fasiləsiz döngəyə salardı.
                if (value > 0) seconds = value;
            }

            if (_limits is not null)
            {
                CanStartNew = await _limits
                    .GetBoolAsync(scope, SystemLimitKey.InterBranchChatEnabled, ct)
                    .ConfigureAwait(true);
                _soundEnabled = await _limits
                    .GetBoolAsync(scope, SystemLimitKey.ChatNotificationSoundEnabled, ct)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Ekran bağlandı — taymer onsuz da işə salınmayacaq.
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "BRANCH_CHAT_LIMITS_FALLBACK");
        }
        _poll.Interval = TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Yeni qoşulma üçün ömür mənbəyini bərpa edir — bax <see cref="LoadAsync"/>.
    /// Bağlanmamış vəziyyətdə HEÇ NƏ etmir, yəni adi (bir dəfəlik) yükləmə yolu dəyişmir.
    /// </summary>
    private void Rearm()
    {
        if (!_disposed) return;
        _lifetime = new CancellationTokenSource();
        _disposed = false;
    }

    /// <summary>
    /// <b>«EKRANDAN AYRILDI», «obyekt öldü» YOX.</b> View <c>Unloaded</c>-də bunu çağırır:
    /// poll taymeri dayanır və uçuşdakı sorğular ləğv olunur.
    ///
    /// <para>
    /// <b>Niyə təkrar çağırışa dözür:</b> WPF <c>Unloaded</c>-i bir neçə dəfə atəşləyə bilər
    /// (şablon/tema dəyişikliyi, <c>TabControl</c>-da görünüş keçidi). Qorumasız versiyada
    /// ikinci çağırış artıq bağlanmış <c>CancellationTokenSource</c>-a toxunub
    /// <c>ObjectDisposedException</c> atardı — yəni ekranı bağlamaq PROQRAMI çökdürərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə geri dönüşlüdür:</b> eyni view yenidən ağaca qoşula bilər və
    /// <c>ViewLoadHook</c> <see cref="LoadAsync"/>-i təkrar çağırır. «Bir dəfə bağlandı,
    /// həmişəlik ölü» seçsəydik ekran heç bir xəta vermədən yenilənməyi dayandırardı —
    /// bu layihədə ən qadağan olunan uğursuzluq forması. <see cref="Rearm"/> ömrü bərpa edir.
    /// </para>
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _poll.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Filial seçicisinin bir sətri.</summary>
public sealed record BranchOption(Guid StoreId, string Name, string Code)
{
    public string Display => string.IsNullOrWhiteSpace(Code) ? Name : $"{Name} ({Code})";
}

/// <summary>
/// Sol paneldəki bir danışıq.
///
/// <para>
/// <b>Sahələr DƏYİŞKƏNDİR (<c>init</c> deyil) və bu QƏSDƏNDİR:</b> poll tiki sətirləri
/// yenidən qurmur, <see cref="Apply"/> ilə YERİNDƏ yeniləyir (bax
/// <c>InterBranchChatViewModel.MergeConversations</c>). Yalnız kimlik sahələri
/// (<see cref="TicketId"/>, <see cref="OtherStoreId"/>) dəyişməzdir — onlar sətrin
/// «kim olduğu»dur və dəyişsəydi sətir başqa danışığa çevrilərdi.
/// </para>
/// </summary>
public partial class BranchConversationRow : ObservableObject
{
    public Guid TicketId { get; init; }
    public Guid OtherStoreId { get; init; }

    [ObservableProperty] private string _otherStoreName = string.Empty;
    [ObservableProperty] private string _subject = string.Empty;
    [ObservableProperty] private SupportTicketStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastMessageDisplay))]
    private DateTimeOffset _lastMessageAt;

    [ObservableProperty] private bool _isUrgent;

    /// <summary>Badge. Söhbət açılanda sıfırlanır, ona görə dəyişkəndir.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int _unreadCount;

    /// <summary>
    /// Bu poll dövründə YENİ mesaj gəldi — ekran onu yumşaq animasiya ilə göstərir.
    /// Söhbət açılanda sönür.
    ///
    /// <para>
    /// <see cref="Apply"/> bu bayrağa TOXUNMUR: o, serverin faktı deyil, EKRANIN öz
    /// vəziyyətidir («istifadəçi hələ baxmayıb»). Serverdən gələn yeniləmə ilə sıfırlansaydı
    /// işarə növbəti tikdə sükutla itərdi.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _hasNewMessage;

    public bool HasUnread => UnreadCount > 0;

    public string LastMessageDisplay => LastMessageAt.ToLocalTime().ToString("dd.MM HH:mm");

    /// <summary>
    /// Serverdən gələn yeni vəziyyəti MÖVCUD sətrə köçürür — yeni nüsxə qurulmur, ona görə
    /// seçim, sürüşdürmə mövqeyi və <see cref="HasNewMessage"/> işarəsi sağ qalır.
    /// </summary>
    public void Apply(BranchConversation c)
    {
        OtherStoreName = string.IsNullOrWhiteSpace(c.OtherStoreName) ? "Naməlum filial" : c.OtherStoreName;
        Subject = c.Subject;
        Status = c.Status;
        LastMessageAt = c.LastMessageAt;
        IsUrgent = c.IsUrgent;
        UnreadCount = c.UnreadCount;
    }

    public static BranchConversationRow From(BranchConversation c)
    {
        var row = new BranchConversationRow
        {
            TicketId = c.TicketId,
            OtherStoreId = c.OtherStoreId,
        };
        row.Apply(c);
        return row;
    }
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
    Guid? SenderStoreId = null,
    /// <summary>Göndərilən, server hələ qəbul etməyən sətir — növbəti yükləmə onu əvəzləyir.</summary>
    bool IsPending = false)
{
    public string TimeDisplay => IsPending ? "göndərilir…" : CreatedAt.ToLocalTime().ToString("dd.MM HH:mm");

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
