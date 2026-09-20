using KompasOS.Core.Domain.Policies;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.LocalAdapters;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Support;

/// <summary>
/// HR/Root üçün Support Inbox — CHAT-1 hazırlayıcı tərəfi.
/// <para>
/// SLA hesabı <see cref="DeveloperConsoleUseCase.BuildInbox"/> üzərindən keçir — «diqqət tələb
/// edən» müraciətlər siyahının başında görünsün. Status keçidi əsl
/// <see cref="SupportChatUseCase.SetStatusAsync"/>-dan gedir; cavab yazma modalı hələ
/// UI-tərəf stub üzərindən yazır (Core-a hazırlayıcı-tərəf «reply» use-case-i əlavə edilənədək).
/// </para>
/// </summary>
public partial class SupportInboxViewModel : ObservableObject
{
    private readonly ISupportInboxSource _source;
    private readonly SupportChatUseCase _chat;
    private readonly DeveloperConsoleUseCase _console;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<SupportInboxViewModel> _log;

    public ObservableCollection<InboxRowViewModel> Rows { get; } = new();
    public ObservableCollection<SupportMessageViewModel> Messages { get; } = new();

    /// <summary>Y-18 — müraciət SİYAHISININ (kanal/status süzgəci) nəsil sayğacı.</summary>
    private readonly LoadGeneration _listLoads = new();

    /// <summary>
    /// Y-18 — seçilmiş müraciətin MESAJLARININ nəsil sayğacı. Ayrıca sayğacdır, çünki
    /// mesajlar həm seçim dəyişəndə, həm siyahı yenilənəndə yüklənir və bu iki axın
    /// bir-birini ləğv etməməlidir.
    /// </summary>
    private readonly LoadGeneration _messageLoads = new();

    /// <summary>
    /// Kanal süzgəcinin seçimləri; birinci element <c>null</c> = «Bütün kanallar».
    ///
    /// <para>
    /// <b>Nə sınmışdı (#F7):</b> siyahı ŞƏRTSİZ sabit massiv idi və
    /// <see cref="SupportChannel.Internal"/>-ı HƏR operatora göstərirdi, halbuki daxili
    /// müraciətlər ayrıca <see cref="Permission.CanViewInternalRequests"/> tələb edir.
    /// <c>can_view_internal_requests</c> olmayan operator «Daxili» seçəndə sətirlər
    /// aşağıda — müştəri tərəfdə — atılırdı və ekran heç bir səbəb göstərmədən
    /// «0 müraciət» yazırdı. CLAUDE.md qaydası bunu qadağan edir: «Bölməni görmək =
    /// icazəyə malik olmaq» — bölmə SÖNÜK halda belə göstərilmir, seçim ÜMUMİYYƏTLƏ
    /// siyahıda olmamalıdır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <see cref="ObservableCollection{T}"/>, niyə sabit massiv yox:</b> icazə dəsti
    /// (<c>ICurrentActorContext.SetOverrides</c>) konstruktordan SONRA da təyin oluna bilir,
    /// ona görə siyahı <see cref="LoadAsync"/>-də CARİ icazə ilə yenidən qurulur və XAML-in
    /// <c>ItemsSource</c> bağlaması bu dəyişikliyi görməlidir (sabit massivdə görməzdi).
    /// Ara vəziyyət FAIL-CLOSED-dur: konstruktor icazəni təsdiqləyə bilmirsə «Daxili»
    /// siyahıya heç düşmür — sonradan əlavə olunur, əvvəlcə göstərilib geri alınmır.
    /// </para>
    /// </summary>
    public ObservableCollection<SupportChannel?> ChannelOptions { get; } = new();

    /// <summary>
    /// Kanal siyahısı yenidən qurularkən <see cref="OnChannelFilterChanged"/>-in avtomatik
    /// <see cref="RefreshAsync"/> buraxmasını kəsir: <c>Clear()</c> ComboBox seçimini
    /// null-a salır və bu, <see cref="LoadAsync"/>-in onsuz da çağıracağı yükləmənin
    /// üstünə İKİNCİ paralel sorğu qoyardı (naxış: <c>DailyAttendanceSheetViewModel</c>).
    /// </summary>
    private bool _suppressAutoReload;

    /// <summary>
    /// İcazəsiz operatorun görə biləcəyi kanalların DB mətnləri — <b>AĞ siyahı</b>.
    ///
    /// <para>
    /// <b>Sahənin adı ilə məzmunu uyğun GƏLMİR:</b> <see cref="TicketRecord.TenantName"/>
    /// bu ekranda kirayəçi adını yox, KANAL mətnini daşıyır — <c>ListSqlTemplate</c>-in
    /// 7-ci sütunu <c>t.channel::text</c>-dir (adapter şərhi: qutu onsuz da bir şirkətin
    /// daxilindədir, kirayəçi adı üçün əlavə JOIN dəyməzdi). Sahəni yenidən adlandırmaq
    /// <c>TicketRecord</c>-u və onun bütün çağıranlarını (Core, adapterlər, digər
    /// ViewModel-lər) dəyişdirərdi — ona görə burada YALNIZ sənədləşdirilir və müqayisə
    /// möhkəmləndirilir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə AĞ siyahı, «INTERNAL deyilsə buraxılır» QARA siyahısı yox:</b> qara siyahı
    /// yalnız bir mətnə baxır — sahə bir gün həqiqi kirayəçi adı ilə doldurulsa (və ya
    /// <c>support_channel</c> enum-una yeni məxfi kanal əlavə edilsə) süzgəc heç bir xəta
    /// vermədən AÇILARDI: sükutlu təhlükəsizlik qüsuru. Ağ siyahı əks istiqamətdə sınır —
    /// tanınmayan mətn GİZLƏNİR və səbəb loqa düşür.
    /// </para>
    ///
    /// <para>
    /// Mətnlər literal yazılmır, <see cref="SupabaseSupportInboxSource.ChannelToDb"/>-dan
    /// gəlir: dəyər məhz həmin xəritədən doğur, təkrar literal isə xəritə dəyişəndə
    /// sükutla köhnələrdi.
    /// </para>
    /// </summary>
    private static readonly string[] ChannelTextsWithoutInternalPermission =
    {
        SupabaseSupportInboxSource.ChannelToDb(SupportChannel.Technical),
        SupabaseSupportInboxSource.ChannelToDb(SupportChannel.Branch),
    };

    /// <summary>
    /// Süzgəc siyahısı sxemdəki <c>ticket_status</c> enum-u ilə TAM üst-üstə düşür.
    /// <c>InProgress</c> əvvəl BURADA da, domendə də yox idi — nəticədə həmin statusdakı
    /// biletlər heç bir süzgəclə tapıla bilmirdi.
    /// </summary>
    public IReadOnlyList<SupportTicketStatus?> StatusOptions { get; } = new SupportTicketStatus?[]
    {
        null, SupportTicketStatus.Open, SupportTicketStatus.InProgress,
        SupportTicketStatus.Waiting, SupportTicketStatus.Resolved, SupportTicketStatus.Closed
    };

    [ObservableProperty] private SupportChannel? _channelFilter;

    /// <summary>Mövzu VƏ mesaj gövdəsi üzrə axtarış (SQL-də ILIKE).</summary>
    [ObservableProperty] private string? _searchText;

    /// <summary>Yaranma tarixinin aşağı/yuxarı həddi. Yuxarı hədd GÜNÜN SONUNA qədər sayılır.</summary>
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;

    /// <summary>
    /// Filial süzgəci. Birinci element <c>null</c> = «Bütün filiallar» — boş sətir
    /// istifadəçiyə heç nə demədiyi üçün siyahı ayrıca sinif ilə qurulur.
    /// </summary>
    public ObservableCollection<StoreFilterOption> StoreOptions { get; } = new();
    [ObservableProperty] private StoreFilterOption? _storeFilter;
    [ObservableProperty] private SupportTicketStatus? _statusFilter = SupportTicketStatus.Open;
    [ObservableProperty] private InboxRowViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _selectedSubject = string.Empty;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    private readonly ISystemLimits? _limits;

    /// <summary>Filial süzgəcinin mənbəyi. <c>null</c> = süzgəc göstərilmir (test qurğusu).</summary>
    private readonly IStoreRepository? _stores;

    /// <param name="limits">
    /// SLA hədlərinin mənbəyi. <b>Nə sınmışdı (#55):</b> hədlər <c>Thresholds</c> record-unun
    /// defolt dəyərlərində sabit idi (4 saat / 24 saat) və çağıran onları ötürmürdü, halbuki
    /// DB defoltları TAMAM FƏRQLİ idi (24 saat / 72 saat). Yəni panel «SLA pozuldu» deyəndə
    /// müqavilədəki SLA ilə heç bir əlaqəsi yox idi.
    /// </param>
    public SupportInboxViewModel(
        ISupportInboxSource source,
        SupportChatUseCase chat,
        DeveloperConsoleUseCase console,
        ICurrentActorContext actor,
        ILogger<SupportInboxViewModel> log,
        ISystemLimits? limits = null,
        IStoreRepository? stores = null)
    {
        _source = source;
        _chat = chat;
        _console = console;
        _actor = actor;
        _log = log;
        _limits = limits;
        _stores = stores;

        // Siyahı DƏRHAL qurulur ki, ekran `LoadAsync`-dən əvvəl göstərilsə belə boş
        // ComboBox görünməsin — fail-closed: icazə yoxdursa «Daxili» yoxdur.
        RebuildChannelOptions();
    }

    /// <summary>
    /// Kanal seçimlərini CARİ icazəyə görə qurur — «görmək = icazəyə malik olmaq».
    ///
    /// <para>
    /// İdempotentdir: dəyişiklik yoxdursa kolleksiyaya TOXUNMUR. Toxunsaydı hər çağırış
    /// ComboBox seçimini sıfırlayar və operatorun qoyduğu süzgəc altından itərdi.
    /// </para>
    /// </summary>
    private void RebuildChannelOptions()
    {
        var wanted = _actor.HasPermission(Permission.CanViewInternalRequests)
            ? new SupportChannel?[]
              { null, SupportChannel.Technical, SupportChannel.Internal, SupportChannel.Branch }
            : new SupportChannel?[]
              { null, SupportChannel.Technical, SupportChannel.Branch };

        if (ChannelOptions.SequenceEqual(wanted)) return;

        var previous = ChannelFilter;
        _suppressAutoReload = true;
        try
        {
            ChannelOptions.Clear();
            foreach (var c in wanted) ChannelOptions.Add(c);

            // `Clear()` ComboBox seçimini null-a saldığı üçün əvvəlki süzgəc ƏL İLƏ bərpa
            // olunur — HƏLƏ icazəlidirsə. İcazəsizdirsə (məs. «Daxili» icazə geri alınıb)
            // null qalır: «bütün kanallar» görünüşü icazəsiz sətirləri onsuz da
            // `RefreshAsync`-də sətir-sətir süzür.
            ChannelFilter = ChannelOptions.Contains(previous) ? previous : null;
        }
        finally { _suppressAutoReload = false; }
    }

    /// <summary>SLA hədlərini limitlərdən qurur; oxunmasa record defoltları qalır.</summary>
    private async Task<DeveloperConsoleUseCase.Thresholds?> ResolveThresholdsAsync(
        CancellationToken ct = default)
    {
        if (_limits is null) return null;
        try
        {
            var scope = _actor.CurrentScope;
            var first = await _limits.GetIntAsync(scope, SystemLimitKey.SupportFirstResponseSlaHours, ct)
                .ConfigureAwait(true);
            var resolve = await _limits.GetIntAsync(scope, SystemLimitKey.SupportResolutionSlaHours, ct)
                .ConfigureAwait(true);
            var ratio = (double)await _limits
                .GetDecimalAsync(scope, SystemLimitKey.SupportSlaAtRiskRatio, ct).ConfigureAwait(true);

            var d = new DeveloperConsoleUseCase.Thresholds();
            return new DeveloperConsoleUseCase.Thresholds(
                FirstResponseSlaHours: first > 0 ? first : d.FirstResponseSlaHours,
                ResolutionSlaHours: resolve > 0 ? resolve : d.ResolutionSlaHours,
                AtRiskRatio: ratio is > 0 and <= 1 ? ratio : d.AtRiskRatio);
        }
        catch (Exception ex)
        {
            // Limit oxunmadısa inbox YENƏ göstərilir — record defoltları ilə.
            _log.LogDebug(ex, "SUPPORT_SLA_FALLBACK");
            return null;
        }
    }

    public async Task LoadAsync()
    {
        // İcazə dəsti (grant/revoke override-ları) login-dən SONRA təyin olunur — VM isə
        // `AddTransient`-dir və naviqasiya anında qurulur. Konstruktor fail-closed qurduğu
        // üçün burada yenidən qurmaq yalnız GENİŞLƏNDİRƏ bilər: ara vəziyyətdə icazəsiz
        // seçim sızmır.
        RebuildChannelOptions();
        await LoadStoreOptionsAsync().ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Filial siyahısı BİR DƏFƏ yüklənir — hər süzgəc dəyişikliyində yenidən oxusaydıq,
    /// operator siyahını açıq saxlayarkən sətirlər altından dəyişərdi.
    /// </summary>
    private async Task LoadStoreOptionsAsync()
    {
        if (_stores is null || StoreOptions.Count > 0) return;
        try
        {
            var all = await _stores.ListAsync(_actor.CurrentScope, includeInactive: true)
                .ConfigureAwait(true);
            StoreOptions.Clear();
            StoreOptions.Add(new StoreFilterOption(null, "Bütün filiallar"));
            foreach (var st in all)
                StoreOptions.Add(new StoreFilterOption(st.Id, st.Name));
            StoreFilter ??= StoreOptions[0];
        }
        catch (Exception ex)
        {
            // Süzgəc yüklənmədisə qutu YENƏ işləyir — sadəcə filial üzrə daraltma olmur.
            _log.LogDebug(ex, "SUPPORT_STORE_FILTER_UNAVAILABLE");
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var load = _listLoads.Begin();
        try
        {
            IsBusy = true;
            StatusMessage = "Müraciətlər yüklənir…";

            // #61 — DAXİLİ kanal ayrıca icazə tələb edir (`can_view_internal_requests`).
            // İşçinin öz CEO/HR-ına yazdığı müraciət texniki dəstək biletindən FƏRQLİ
            // məxfilikdədir — şikayət, kadr məsələsi ola bilər. Əvvəl bayraq kataloqda vardı,
            // kod ona heç vaxt baxmırdı: qutuya girən hər kəs hər iki kanalı görürdü.
            var canSeeInternal = _actor.HasPermission(Permission.CanViewInternalRequests);

            // #F7 İKİNCİ qat (birinci — seçimin `ChannelOptions`-da olmaması): süzgəc hər hansı
            // kod yolu ilə (testdən, gələcək dərin-keçid marşrutundan, icazə ORTADA geri
            // alınıb) `Internal`-a qalsa belə sorğu həmin kanalı SORUŞMUR. Sətir süzgəci
            // tək qat olaraq kifayət etmir — DB-yə icazəsiz sual göndərmək özü də izdir.
            SupportChannel? channel = !canSeeInternal && ChannelFilter == SupportChannel.Internal
                ? null
                : ChannelFilter;

            var records = await _source.ListAsync(
                ScopeTenantId, channel, StatusFilter, SearchText,
                CalendarDay.ToUtcDayStart(FromDate),
                CalendarDay.ToUtcDayStart(ToDate),
                StoreFilter?.StoreId);

            // Sətir süzgəci BURADA, göstərişdən əvvəl: `ListAsync`-də etsəydik, port hər
            // çağıranda icazəni bilməli olardı və oxu-modeli səlahiyyət qərarına qarışardı.
            if (!canSeeInternal)
            {
                var beforeCount = records.Count;
                records = records.Where(IsVisibleWithoutInternalPermission).ToList();
                if (records.Count != beforeCount)
                {
                    // Sayı YALNIZ loqa yazılır, ekrana YOX: «N sətir gizlədildi» yazısı
                    // daxili müraciətlərin mövcudluğunu icazəsiz operatora söyləyərdi.
                    _log.LogDebug("SUPPORT_INBOX_INTERNAL_HIDDEN {Count}", beforeCount - records.Count);
                }
            }

            // Y-18: kanal/status süzgəci gözləmə müddətində dəyişibsə bu nəticə köhnəlib.
            if (load.IsStale) return;

            // #55 — SLA hədləri artıq `system_limits`-dən gəlir; əvvəl record defoltları
            // (4/24 saat) işləyirdi və DB defoltları (24/72) ilə ZİDD idi.
            var views = _console.BuildInbox(records, DateTimeOffset.UtcNow,
                await ResolveThresholdsAsync().ConfigureAwait(true));
            Rows.Clear();
            foreach (var v in views)
                Rows.Add(new InboxRowViewModel(v));
            StatusMessage = $"{Rows.Count} müraciət ({Rows.Count(r => r.NeedsAttention)}-i diqqət tələb edir).";
            if (Selected is null || !Rows.Any(r => r.TicketId == Selected.TicketId))
                Selected = Rows.FirstOrDefault();
            await LoadMessagesAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Support inbox yüklənmədi");
            if (!load.IsStale) StatusMessage = UserFacingError.Describe(ex);
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    partial void OnSelectedChanged(InboxRowViewModel? value)
    {
        // `LoadMessagesAsync` istisna sızdıra bilir (repository xətası) və bura setter-dir —
        // sızan istisna müşahidə olunmayan Task kimi sükutla itərdi.
        _ = LoadMessagesSafeAsync();
    }

    /// <summary>
    /// Yalnız BU süzgəc bayraqla qorunur: kolleksiyanı yenidən quran yeganə yer
    /// <see cref="RebuildChannelOptions"/>-dur və o, ComboBox seçimini məcburi sıfırlayır.
    /// Qalan süzgəclər yalnız operatorun öz hərəkəti ilə dəyişir — onlara bayraq əlavə etmək
    /// heç nəyi qorumadan gizli vəziyyət artırardı.
    /// </summary>
    partial void OnChannelFilterChanged(SupportChannel? value)
    {
        if (!_suppressAutoReload) _ = RefreshAsync();
    }

    partial void OnStatusFilterChanged(SupportTicketStatus? value) => _ = RefreshAsync();
    partial void OnSearchTextChanged(string? value) => _ = RefreshAsync();
    partial void OnFromDateChanged(DateTime? value) => _ = RefreshAsync();
    partial void OnToDateChanged(DateTime? value) => _ = RefreshAsync();
    partial void OnStoreFilterChanged(StoreFilterOption? value) => _ = RefreshAsync();

    /// <summary>
    /// Sətir <c>can_view_internal_requests</c> OLMADAN göstərilə bilərmi.
    ///
    /// <para>
    /// Müqayisə <see cref="ChannelTextsWithoutInternalPermission"/> ağ siyahısı ilə gedir:
    /// tanınmayan (və ya boş) kanal mətni GİZLƏNİR. Əvvəlki forma — «INTERNAL deyilsə
    /// göstər» — sahənin məzmunu dəyişən gün sükutla açılan qara siyahı idi.
    /// </para>
    /// </summary>
    private bool IsVisibleWithoutInternalPermission(TicketRecord record)
    {
        var channelText = record.TenantName?.Trim();
        foreach (var allowed in ChannelTextsWithoutInternalPermission)
        {
            if (string.Equals(channelText, allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Gizlədirik, amma SÜKUTLA yox: tanınmayan mətn ya sxem dəyişikliyinin, ya da
        // sahənin başqa məzmun daşımağa başlamasının İLK əlamətidir — loq olmasa bu,
        // «bir gün siyahı boşaldı» şikayəti kimi gələrdi.
        _log.LogDebug("SUPPORT_INBOX_UNKNOWN_CHANNEL_HIDDEN {Channel}", channelText);
        return false;
    }

    private async Task LoadMessagesSafeAsync()
    {
        try { await LoadMessagesAsync(); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Müraciət mesajları yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex);
        }
    }

    private async Task LoadMessagesAsync()
    {
        var load = _messageLoads.Begin();

        var selected = Selected;
        if (selected is null)
        {
            Messages.Clear();
            SelectedSubject = string.Empty;
            return;
        }
        SelectedSubject = selected.Subject;
        if (!Guid.TryParse(selected.TicketId, out var guid))
        {
            Messages.Clear();
            return;
        }

        var msgs = await _source.MessagesAsync(guid);

        // Y-18: operator gözləmə müddətində başqa müraciət seçibsə bu mesajlar BAŞQA
        // müraciətə aiddir — onları göstərmək dəstək cavabını səhv sətrə yazmağa aparır.
        if (load.IsStale) return;

        Messages.Clear();
        foreach (var m in msgs.OrderBy(m => m.CreatedAt))
            Messages.Add(new SupportMessageViewModel(m));
    }

    [RelayCommand]
    private async Task ReplyAsync()
    {
        if (Selected is null || !Guid.TryParse(Selected.TicketId, out var guid)) return;
        var body = ReasonInputWindow.Prompt(
            "Cavab yaz",
            $"«{Selected.Subject}» müraciətinə cavab (ən az 2 simvol).",
            2,
            hint: "Cavab mətni");
        if (string.IsNullOrWhiteSpace(body)) return;
        try
        {
            // İKİ KANAL SİNXRON: use-case həm `support_messages`-ə yazır, həm (kanal və
            // TELEGRAM_NOTIFY_MODE icazə verirsə) Telegram-a göndərir və audit sətrini
            // yazır. Əvvəl bu çağırış birbaşa UI adapterinə gedirdi — nə icazə, nə audit,
            // nə də Telegram var idi.
            var result = await _chat.ReplyAsync(ScopeTenantId, _actor.ActorId, guid, body);
            StatusMessage = result.Outcome switch
            {
                SupportChatOutcome.Ok => "Cavab göndərildi.",
                SupportChatOutcome.Denied => "Bu kanalı cavablamaq icazəniz yoxdur.",
                SupportChatOutcome.NotFound => "Müraciət tapılmadı.",
                SupportChatOutcome.InvalidBody => "Cavab çox qısa və ya çox uzundur.",
                SupportChatOutcome.UntrustedClock => "Server vaxtı təsdiqlənmədi — cavab yazılmadı.",
                _ => $"Nəticə: {result.Outcome}",
            };
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cavab əlavə edilmədi");
            StatusMessage = UserFacingError.Describe(ex);
        }
    }

    /// <summary>«Üzərində işləyirik» — müraciət qəbul olundu, həll axtarılır.</summary>
    [RelayCommand]
    private async Task MarkInProgressAsync() => await SetStatusAsync(SupportTicketStatus.InProgress);

    /// <summary>«Məlumat gözlənilir» — top DB-də <c>WAITING_CUSTOMER</c>.</summary>
    [RelayCommand]
    private async Task MarkWaitingAsync() => await SetStatusAsync(SupportTicketStatus.Waiting);

    [RelayCommand]
    private async Task MarkResolvedAsync() => await SetStatusAsync(SupportTicketStatus.Resolved);

    [RelayCommand]
    private async Task MarkClosedAsync() => await SetStatusAsync(SupportTicketStatus.Closed);

    [RelayCommand]
    private async Task ReopenAsync() => await SetStatusAsync(SupportTicketStatus.Open);

    private async Task SetStatusAsync(SupportTicketStatus target)
    {
        if (Selected is null || !Guid.TryParse(Selected.TicketId, out var guid)) return;
        try
        {
            var result = await _chat.SetStatusAsync(ScopeTenantId, _actor.ActorId, guid, target);
            switch (result.Outcome)
            {
                case SupportChatOutcome.Ok:
                    StatusMessage = $"Status dəyişdirildi: {target}";
                    await RefreshAsync();
                    break;
                case SupportChatOutcome.InvalidState:
                    StatusMessage = $"Bu keçid icazə verilmir ({Selected.StatusAz} → {target}).";
                    break;
                case SupportChatOutcome.NotFound:
                    StatusMessage = "Müraciət tapılmadı.";
                    break;
                default:
                    StatusMessage = $"Nəticə: {result.Outcome}";
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Status dəyişikliyi uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
    }
}

/// <summary>Filial süzgəcinin bir sətri. <c>StoreId == null</c> = «Bütün filiallar».</summary>
public sealed record StoreFilterOption(Guid? StoreId, string Name);

public sealed class InboxRowViewModel
{
    public InboxRowViewModel(TicketView v)
    {
        View = v;
        TicketId = v.Record.TicketId;
        Subject = v.Record.Subject;
        TenantName = v.Record.TenantName;
        CreatedText = v.Record.CreatedAt.LocalDateTime.ToString("MM-dd HH:mm");
        AgeText = $"{v.AgeHours:F1} saat";
        NeedsAttention = v.NeedsAttention;
        SlaText = $"Cavab: {v.ResponseSla.LabelAz()} • Həll: {v.ResolutionSla.LabelAz()}";
        StatusAz = v.Record.Status;
        AttentionBadge = v.NeedsAttention ? "State.Danger" : "State.Success";
    }
    public TicketView View { get; }
    public string TicketId { get; }
    public string Subject { get; }
    public string TenantName { get; }
    public string CreatedText { get; }
    public string AgeText { get; }
    public bool NeedsAttention { get; }
    public string SlaText { get; }
    public string StatusAz { get; }
    public string AttentionBadge { get; }
}

public sealed class SupportMessageViewModel
{
    public SupportMessageViewModel(SupportMessage m)
    {
        Message = m;
        WhenText = m.CreatedAt.LocalDateTime.ToString("MM-dd HH:mm");
        AlignRight = m.IsFromDeveloper;
        Author = m.IsFromDeveloper ? "Dəstək" : (m.FromTelegram ? "Telegram" : "İşçi");
    }
    public SupportMessage Message { get; }
    public string WhenText { get; }
    public bool AlignRight { get; }
    public string Author { get; }
}
