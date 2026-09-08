using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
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
/// </summary>
public partial class ChatArchiveViewModel : ObservableObject
{
    /// <summary>Root oxunmasa istifadə olunan saxlanma müddəti — <c>DefaultLimits</c> ilə eyni.</summary>
    public const int FallbackRetentionDays = 730;

    private readonly ChatArchiveUseCase _archive;
    private readonly IStoreRepository? _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ISystemLimits? _limits;
    private readonly ILogger<ChatArchiveViewModel> _log;

    private readonly LoadGeneration _listLoads = new();
    private readonly LoadGeneration _messageLoads = new();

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

    [RelayCommand]
    public async Task LoadAsync()
    {
        await ApplyRetentionAsync().ConfigureAwait(true);
        await LoadStoreOptionsAsync().ConfigureAwait(true);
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
            if (_limits is not null)
            {
                var days = await _limits
                    .GetIntAsync(_actor.CurrentScope, SystemLimitKey.ChatLogRetentionDays)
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
        try
        {
            var all = await _stores.ListAsync(_actor.CurrentScope, includeInactive: true).ConfigureAwait(true);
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
                .ListAsync(_actor.CurrentScope.TenantId, _actor.ActorId, filter)
                .ConfigureAwait(true);
            if (token.IsStale) return;

            var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
            Rows.Clear();
            foreach (var c in rows) Rows.Add(new ArchiveRow(c, cutoff));
            StatusMessage = $"{Rows.Count} söhbət • saxlanma müddəti {RetentionDays} gün.";
        }
        catch (UnauthorizedAccessException ex)
        {
            // Sükutlu boş siyahı operatoru «arxivdə heç nə yoxdur» qənaətinə gətirərdi.
            LoadFailed = true;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "CHAT_ARCHIVE_LOAD_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Arxiv yüklənmədi");
        }
        finally
        {
            if (!token.IsStale) IsBusy = false;
        }
    }

    partial void OnChannelFilterChanged(SupportChannel? value) => _ = RefreshAsync();
    partial void OnStoreFilterChanged(StoreFilterOption? value) => _ = RefreshAsync();
    partial void OnSearchTextChanged(string? value) => _ = RefreshAsync();
    partial void OnFromDateChanged(DateTime? value) => _ = RefreshAsync();
    partial void OnToDateChanged(DateTime? value) => _ = RefreshAsync();
    partial void OnSelectedChanged(ArchiveRow? value) => _ = OpenSelectedAsync();

    private async Task OpenSelectedAsync()
    {
        var row = Selected;
        if (row is null)
        {
            Messages.Clear();
            return;
        }

        var token = _messageLoads.Begin();
        try
        {
            var msgs = await _archive
                .OpenAsync(_actor.CurrentScope.TenantId, _actor.ActorId, row.TicketId)
                .ConfigureAwait(true);
            if (token.IsStale) return;

            Messages.Clear();
            foreach (var m in msgs) Messages.Add(m);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "CHAT_ARCHIVE_OPEN_FAILED");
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
