using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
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
/// SÖHBƏT ARXİVİ — Root panelindən bütün keçmiş yazışmalar.
///
/// <para>
/// <b>Saxlanma müddəti (<c>CHAT_LOG_RETENTION_DAYS</c>) MƏLUMAT SİLMİR.</b> O, yalnız
/// ekranın DEFOLT pəncərəsini təyin edir və ondan köhnə söhbətləri «müddəti keçib» kimi
/// nişanlayır. Bu, qəsdli seçimdir: tapşırığın öz qırmızı xətti «bütün loglar qalmalıdır»
/// deyir, ona görə avtomatik silmə və ya anonimləşdirmə TƏTBİQ EDİLMƏDİ — operator tarix
/// aralığını genişləndirməklə istənilən köhnə yazışmanı tam oxuya bilir.
/// </para>
///
/// <para>
/// <b>Hər açılış auditlənir:</b> söhbətə klikləmək <c>chat.archive.viewed</c> sətri yazır.
/// Bu, ekranın yavaşlaması deyil — arxivin özü nəzarətsiz qalmamalıdır.
/// </para>
///
/// <para>
/// <b>Siyahı sorğusu da auditlənir</b> (<c>chat.archive.listed</c>) — axtarış mesaj
/// gövdəsinə tətbiq olunur, yəni siyahının ÖZÜ məzmun daşıyır. Bu, ekranın üzərinə bir
/// öhdəlik qoyur: hər sorğu bir jurnal sətridir, ona görə ekran SORĞU ATMAQDA xəsis olmalıdır
/// (bax <see cref="SearchDebounceMilliseconds"/> və yükləmə zamanı avto-yeniləmənin
/// dayandırılması). Auditi atlamaq yox, ARTIQ sorğunu atmaq düzgün həlldir.
/// </para>
/// </summary>
public partial class ChatArchiveViewModel : ObservableObject
{
    /// <summary>Root oxunmasa istifadə olunan saxlanma müddəti — <c>DefaultLimits</c> ilə eyni.</summary>
    public const int FallbackRetentionDays = 730;

    /// <summary>
    /// Axtarış qutusunda yazı DAYANDIQDAN sonra sorğunun gözlədiyi müddət (millisaniyə).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>OnSearchTextChanged</c> HƏR HƏRFDƏ <c>RefreshAsync</c>
    /// atəşləyirdi. Siyahı sorğusu auditlənməyə başlayandan sonra bu, «kassa» sözü üçün
    /// beş ayrı <c>chat.archive.listed</c> sətri (<c>k</c>, <c>ka</c>, <c>kas</c>, …) demək
    /// olardı — jurnal yarımçıq ifadələrlə dolar və həqiqi axtarışı tapmaq mümkün olmazdı.
    /// Yəni audit izi TEXNİKİ olaraq mövcud, PRAKTİK olaraq yararsız olardı.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə debounce, «auditi atla» deyil:</b> sükutla audit atlamaq qadağandır
    /// (CLAUDE.md §5) — və use-case səviyyəsində atlasaydıq, həmin use-case-i çağıran
    /// İSTƏNİLƏN başqa kod da izsiz qalardı. Ziddiyyət düzgün qatda həll olunur: use-case
    /// hər sorğunu yazır, EKRAN isə artıq sorğu göndərmir. Nəticə: bir «düşünülmüş»
    /// axtarış = bir sorğu = bir jurnal sətri.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə Root parametri deyil:</b> dəyər nə biznes qaydasıdır, nə də limit — audit
    /// jurnalının oxunaqlılığını qoruyan UI erqonomikasıdır. Root onu 0-a endirsəydi
    /// jurnal yenidən hərf-hərf sətirlərlə dolardı, yəni düzəliş sükutla geri alınardı;
    /// böyük dəyərdə isə axtarış «cavab vermir» kimi görünərdi. 400 ms insanın yazı
    /// fasiləsinin adi həddidir.
    /// </para>
    /// </summary>
    public const int SearchDebounceMilliseconds = 400;

    /// <summary>
    /// Root sessiyasında şirkət seçilməyəndə göstərilən mətn.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> ekran <c>_actor.CurrentScope</c> oxuyurdu. Vendor Root
    /// sessiyasında bu, seçilmiş şirkəti GÖRMƏZDƏN gəlirdi; şirkət seçilməmişdisə isə
    /// <c>CurrentScope.TenantId</c> Root sentinelini qaytarırdı və
    /// <c>TenantScope.Create(sentinel)</c> «Root sentinel-i adi tenant kimi qəbul edilmir»
    /// istisnası atırdı. Ümumi <c>catch</c> onu «Arxiv yüklənmədi»-yə çevirirdi — yəni
    /// <c>can_view_chat_archive</c> ROOT_ONLY olduğu halda ekran məhz Root sessiyasında
    /// sınırdı və səbəb daxili API məsləhəti kimi görünürdü.
    /// </para>
    /// </summary>
    private const string RootTenantRequiredAz =
        "Söhbət arxivi bir şirkətin sənədidir — yuxarıdakı «Şirkət» seçicisindən şirkəti seçin.";

    private readonly ChatArchiveUseCase _archive;
    private readonly IStoreRepository? _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ISystemLimits? _limits;
    private readonly ILogger<ChatArchiveViewModel> _log;

    private readonly LoadGeneration _listLoads = new();
    private readonly LoadGeneration _messageLoads = new();

    /// <summary>
    /// Axtarış debounce-unun nəsil sayğacı. <see cref="LoadGeneration"/> təkrar işlədilir,
    /// çünki sualı EYNİDİR: «gözləmə bitəndə mən hələ də sonuncuyam?».
    ///
    /// <para>
    /// <b>Niyə <c>DispatcherTimer</c> DEYİL:</b> aktiv taymer Dispatcher-in siyahısında
    /// güclü istinad saxlayır, yəni ViewModel-i GC-dən qoruyur və dayandırılması üçün
    /// <c>IDisposable</c> + View-dən <c>Unloaded</c> qoşqusu tələb edir. Qonşu ekranda məhz
    /// bu naxış naviqasiyadan (və hətta ÇIXIŞDAN) sonra da işləyən orfan poll döngələri
    /// yaratmışdı. Nəsil sayğacı heç nə qeydiyyatdan keçirmir: köhnəlmiş <c>Task.Delay</c>
    /// sadəcə bitib atılır.
    /// </para>
    /// </summary>
    private readonly LoadGeneration _searchDebounce = new();

    /// <summary>
    /// İlkin yükləmə zamanı xassə dəyişikliklərinin avto-yeniləməni atəşləməsini dayandırır.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>LoadAsync</c> əvvəlcə <c>FromDate</c>-i, sonra
    /// <c>StoreFilter</c>-i doldurur və hər ikisi öz <c>On…Changed</c> qoşqusu ilə
    /// <c>RefreshAsync</c> atəşləyirdi; ardınca <c>LoadAsync</c> özü də çağırırdı. Ekranın
    /// BİR dəfə açılması ÜÇ eyni sorğu (indi: üç audit sətri) demək idi. Bayraq adi
    /// <c>bool</c>-dur, çünki bütün bu axın UI thread-indədir (<c>ConfigureAwait(true)</c>) —
    /// paylaşılan vəziyyət deyil.
    /// </para>
    /// </summary>
    private bool _suspendAutoRefresh;

    public ObservableCollection<ArchiveRow> Rows { get; } = new();
    public ObservableCollection<ArchivedMessage> Messages { get; } = new();
    public ObservableCollection<StoreFilterOption> StoreOptions { get; } = new();

    public IReadOnlyList<SupportChannel?> ChannelOptions { get; } = new SupportChannel?[]
    {
        null, SupportChannel.Technical, SupportChannel.Internal, SupportChannel.Branch
    };

    [ObservableProperty] private SupportChannel? _channelFilter;
    [ObservableProperty] private StoreFilterOption? _storeFilter;
    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private ArchiveRow? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private int _retentionDays = FallbackRetentionDays;

    public ChatArchiveViewModel(
        ChatArchiveUseCase archive,
        ICurrentActorContext actor,
        ILogger<ChatArchiveViewModel> log,
        ISystemLimits? limits = null,
        IStoreRepository? stores = null)
    {
        _archive = archive;
        _actor = actor;
        _log = log;
        _limits = limits;
        _stores = stores;
    }

    /// <summary>
    /// Ekranın sorğu göndərdiyi şirkət — <b><c>CurrentScope</c> DEYİL</b>.
    ///
    /// <para>
    /// Layihədəki hakim konvensiya budur (<c>SupportInboxViewModel</c>,
    /// <c>BackupAccessViewModel</c>, <c>CatalogManagementViewModel</c> və onlarla digəri):
    /// adi sessiyada ikisi eynidir, vendor Root sessiyasında isə <c>CurrentScope</c>
    /// cross-tenant Root qalır və başlıqdan seçilmiş şirkəti GÖRMÜR. Arxiv bir şirkətin
    /// sənədidir, ona görə doğru mənbə <see cref="ICurrentActorContext.ActingScope"/>-dur.
    /// </para>
    /// </summary>
    private TenantScope ActingScope => _actor.ActingScope;

    [RelayCommand]
    public async Task LoadAsync()
    {
        // Hazırlıq mərhələsində xassələr DOLDURULUR (tarix, filial) və hər doldurma öz
        // qoşqusu ilə sorğu atəşləyərdi. Bir açılış = bir sorğu = bir audit sətri.
        _suspendAutoRefresh = true;
        try
        {
            await ApplyRetentionAsync().ConfigureAwait(true);
            await LoadStoreOptionsAsync().ConfigureAwait(true);
        }
        finally
        {
            // `finally` MƏCBURİDİR: hazırlıq addımlarından biri gözlənilmədən çöksə belə
            // bayraq açıq qalsaydı, ekran istifadəçi süzgəci dəyişdirəndə SÜKUTLA
            // yenilənməz olardı — ən pis uğursuzluq forması.
            _suspendAutoRefresh = false;
        }

        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Defolt pəncərə saxlanma müddətindən qurulur — operator arxivi açanda dərhal
    /// «hansı dövr saxlanılır» sualının cavabını görür.
    /// </summary>
    private async Task ApplyRetentionAsync()
    {
        try
        {
            // `ISystemLimits` Root scope-u QƏBUL EDİR (tenant filtri düşür), ona görə
            // burada `IsRoot` qapısı yoxdur — şirkət seçilməsə də vendor defoltu oxunur
            // və ekran ən azı «hansı dövr» sualına cavab verə bilir.
            if (_limits is not null)
            {
                var days = await _limits
                    .GetIntAsync(ActingScope, SystemLimitKey.ChatLogRetentionDays)
                    .ConfigureAwait(true);
                if (days > 0) RetentionDays = days;
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "CHAT_ARCHIVE_RETENTION_FALLBACK");
        }

        FromDate ??= DateTime.Today.AddDays(-RetentionDays);
    }

    private async Task LoadStoreOptionsAsync()
    {
        if (_stores is null || StoreOptions.Count > 0) return;

        // Filial siyahısı KONKRET şirkətin məlumatıdır — Root sentineli ilə sorğu
        // ya boş qayıdır, ya da repo tərəfində fail-closed istisna atır. Səbəbi
        // `RefreshAsync` onsuz da açıq mətnlə deyir; burada sadəcə sorğu atılmır.
        if (ActingScope.IsRoot) return;

        try
        {
            var all = await _stores.ListAsync(ActingScope, includeInactive: true).ConfigureAwait(true);
            StoreOptions.Add(new StoreFilterOption(null, "Bütün filiallar"));
            foreach (var s in all) StoreOptions.Add(new StoreFilterOption(s.Id, s.Name));
            StoreFilter ??= StoreOptions[0];
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "CHAT_ARCHIVE_STORES_UNAVAILABLE");
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var scope = ActingScope;

        // Root sessiyasında şirkət seçilməyibsə sorğu ÜMUMİYYƏTLƏ göndərilmir: use-case
        // `TenantScope.Create(sentinel)` ilə istisna atacaq və ümumi `catch` onu daxili
        // API mətninə çevirəcəkdi. `LoadFailed = true` qoyulur ki, `EmptyState` «Arxivdə
        // söhbət yoxdur» YAZMASIN — bilinməyən vəziyyəti təsdiqlənmiş fakt kimi göstərmək
        // boş ekrandan pisdir.
        if (scope.IsRoot)
        {
            // Nəsil artırılır, bilet ATILIR: uçuşda qalmış köhnə yükləmə qayıdanda
            // `IsStale` görüb bu mesajın üzərinə nəticə yazmayacaq.
            _ = _listLoads.Begin();
            Rows.Clear();
            Messages.Clear();
            IsBusy = false;
            LoadFailed = true;
            StatusMessage = RootTenantRequiredAz;
            return;
        }

        var token = _listLoads.Begin();
        IsBusy = true;
        LoadFailed = false;
        try
        {
            var filter = new ChatArchiveFilter(
                Channel: ChannelFilter,
                StoreId: StoreFilter?.StoreId,
                From: CalendarDay.ToUtcDayStart(FromDate),
                To: CalendarDay.ToUtcDayStart(ToDate),
                Search: SearchText);

            var rows = await _archive
                .ListAsync(scope.TenantId, _actor.ActorId, filter)
                .ConfigureAwait(true);
            if (token.IsStale) return;

            var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
            Rows.Clear();
            foreach (var c in rows) Rows.Add(new ArchiveRow(c, cutoff));
            StatusMessage = $"{Rows.Count} söhbət • saxlanma müddəti {RetentionDays} gün.";
        }
        catch (UnauthorizedAccessException ex)
        {
            // İcazə rəddi ARIZA DEYİL — domen qərarıdır və izi audit jurnalındadır
            // (`chat.archive.denied`). Ona görə burada xəta səviyyəli log yazılmır:
            // hər rədd üçün `LogWarning` yazsaydıq, jurnalda həqiqi nasazlıqlar
            // gündəlik «icazən yoxdur» sətirlərinin içində itərdi.
            // Mətn use-case-in öz Azərbaycanca mesajıdır — olduğu kimi göstərilir,
            // çünki sükutlu boş siyahı «arxivdə heç nə yoxdur» kimi oxunardı.
            LoadFailed = true;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            // SƏBƏB İTMİR — loglama və ekran mesajı AYRI qatlardır:
            //   • jurnala istisnanın ÖZÜ (stack ilə) + sorğunun forması düşür, yəni
            //     hansı süzgəclə sındığı sonradan müəyyən edilə bilir;
            //   • ekrana isə `UserFacingError` qərarı çıxır (bizim Azərbaycanca mətnimiz
            //     olduğu kimi, Npgsql/şəbəkə texniki mətni ümumi sətirlə).
            // `LogError`, əvvəlki `LogWarning` deyil: yüklənə bilməyən ekran xəbərdarlıq
            // deyil, nasazlıqdır və default log süzgəcində görünməlidir.
            //
            // ⚠ AXTARIŞ İFADƏSİ JURNALA YAZILMIR — yalnız «var/yox». İfadə mesaj gövdəsi
            // üzrə axtarır, yəni məzmun daşıyır; onun yeri NƏZARƏT ALTINDAKI audit
            // jurnalıdır (`chat.archive.listed`), 30 gün saxlanan mətn log faylı deyil.
            _log.LogError(
                ex,
                "CHAT_ARCHIVE_LOAD_FAILED: kanal={Channel}, filial={Store}, axtarışVar={HasSearch}",
                ChannelFilter, StoreFilter?.StoreId, !string.IsNullOrWhiteSpace(SearchText));
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Arxiv yüklənmədi");
        }
        finally
        {
            if (!token.IsStale) IsBusy = false;
        }
    }

    // Kanal/filial/tarix DİSKRET seçimlərdir — bir klik, bir sorğu, bir audit sətri.
    // Onlar DƏRHAL yenilənir; yalnız axtarış qutusu hərf-hərf yazıldığı üçün gözləyir.
    partial void OnChannelFilterChanged(SupportChannel? value) => RequestRefresh();
    partial void OnStoreFilterChanged(StoreFilterOption? value) => RequestRefresh();
    partial void OnFromDateChanged(DateTime? value) => RequestRefresh();
    partial void OnToDateChanged(DateTime? value) => RequestRefresh();
    partial void OnSearchTextChanged(string? value) => RequestDebouncedSearch();
    partial void OnSelectedChanged(ArchiveRow? value) => _ = OpenSelectedAsync();

    /// <summary>İlkin doldurma zamanı susur, əks halda dərhal yeniləyir.</summary>
    private void RequestRefresh()
    {
        if (_suspendAutoRefresh) return;
        _ = RefreshAsync();
    }

    /// <summary>
    /// Yazı DAYANDIQDAN <see cref="SearchDebounceMilliseconds"/> sonra bir dəfə yeniləyir.
    ///
    /// <para>
    /// Gözləmə boyunca hər yeni hərf sayğacı artırır, ona görə köhnə gözləmə oyanıb
    /// <c>IsStale</c> görür və SORĞU ATMADAN qayıdır — yarımçıq ifadə nə DB-yə, nə də
    /// audit jurnalına düşür.
    /// </para>
    /// </summary>
    private void RequestDebouncedSearch()
    {
        if (_suspendAutoRefresh) return;

        var token = _searchDebounce.Begin();
        _ = WaitThenRefreshAsync(token);
    }

    private async Task WaitThenRefreshAsync(LoadGeneration.LoadToken token)
    {
        // `ConfigureAwait(true)` — davamı UI thread-inə qayıdır, çünki `RefreshAsync`
        // `ObservableCollection`-a toxunur (WPF onu yalnız öz thread-indən qəbul edir).
        await Task.Delay(SearchDebounceMilliseconds).ConfigureAwait(true);
        if (token.IsStale) return;

        await RefreshAsync().ConfigureAwait(true);
    }

    private async Task OpenSelectedAsync()
    {
        var row = Selected;
        if (row is null)
        {
            Messages.Clear();
            return;
        }

        // Siyahı dolu ikən şirkət seçimi ləğv olunarsa (Root başlıqdan «şirkət yoxdur»a
        // qayıdır) klik use-case-də istisna atardı. Mesaj `RefreshAsync`-dəki ilə eynidir —
        // istifadəçi iki fərqli mətnlə eyni səbəbi öyrənməməlidir.
        var scope = ActingScope;
        if (scope.IsRoot)
        {
            Messages.Clear();
            StatusMessage = RootTenantRequiredAz;
            return;
        }

        var token = _messageLoads.Begin();
        try
        {
            var msgs = await _archive
                .OpenAsync(scope.TenantId, _actor.ActorId, row.TicketId)
                .ConfigureAwait(true);
            if (token.IsStale) return;

            Messages.Clear();
            foreach (var m in msgs) Messages.Add(m);
        }
        catch (UnauthorizedAccessException ex)
        {
            // Domen qərarı, nasazlıq deyil (bax `RefreshAsync`-dəki eyni ayrım) — izi
            // audit jurnalındadır, ekrana use-case-in öz mətni çıxır.
            Messages.Clear();
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            // Söhbət açılmayıbsa sağ panel KÖHNƏ söhbəti göstərməməlidir: mesaj
            // «açılmadı» deyərkən ekranda başqa yazışmanın qalması birbaşa yanlış
            // məlumatdır. Mesaj gövdəsi jurnala DÜŞMÜR — yalnız bilet ID-si.
            _log.LogError(ex, "CHAT_ARCHIVE_OPEN_FAILED: bilet={TicketId}", row.TicketId);
            Messages.Clear();
            StatusMessage = UserFacingError.Describe(ex, "Söhbət açılmadı");
        }
    }
}

/// <summary>Arxiv siyahısının bir sətri — ekran üçün hazırlanmış görünüş.</summary>
public sealed class ArchiveRow
{
    public ArchiveRow(ArchivedConversation c, DateTimeOffset retentionCutoff)
    {
        TicketId = c.TicketId;
        ChannelAz = c.Channel.SectionTitleAz();
        Subject = c.Subject;
        StatusAz = c.Status.LabelAz();
        StoreName = string.IsNullOrWhiteSpace(c.StoreName) ? "Mərkəz" : c.StoreName;
        CounterpartName = c.CounterpartName;
        CreatedText = c.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        LastMessageText = c.LastMessageAt?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
        MessageCount = c.MessageCount;
        DeletedMessageCount = c.DeletedMessageCount;

        // «Müddəti keçib» = SİLİNİB demək DEYİL. Sətir yerindədir və tam oxunur;
        // nişan yalnız saxlanma siyasətinin sərhədini görünən edir.
        IsBeyondRetention = c.CreatedAt < retentionCutoff;
    }

    public Guid TicketId { get; }
    public string ChannelAz { get; }
    public string Subject { get; }
    public string StatusAz { get; }
    public string StoreName { get; }
    public string CounterpartName { get; }
    public string CreatedText { get; }
    public string LastMessageText { get; }
    public int MessageCount { get; }
    public int DeletedMessageCount { get; }
    public bool IsBeyondRetention { get; }

    public bool HasDeleted => DeletedMessageCount > 0;

    /// <summary>«A filialı → B filialı» və ya sadəcə filial adı.</summary>
    public string PartiesText =>
        string.IsNullOrWhiteSpace(CounterpartName) ? StoreName : $"{StoreName} → {CounterpartName}";
}
