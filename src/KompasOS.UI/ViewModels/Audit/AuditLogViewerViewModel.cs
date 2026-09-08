using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Audit;

/// <summary>
/// SPEC Faza 6.3 — Audit Log Viewer. Filter + səhifələmə.
/// <para>
/// Baxışın ÖZÜ audit-lənir (use-case daxilində) — VM ayrıca yazmır.
/// «Detalları aç» sətri State-JSON qaytardıqda göstərilir; öz-özünə açılmır ki,
/// böyük JSON blokları siyahını yavaşlatmasın.
/// </para>
/// </summary>
public partial class AuditLogViewerViewModel : ObservableObject
{
    private readonly AuditQueryUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<AuditLogViewerViewModel> _log;

    public ObservableCollection<AuditRow> Rows { get; } = new();
    public ObservableCollection<string> AvailableActions { get; } = new();

    [ObservableProperty] private string? _actionFilter;
    [ObservableProperty] private string? _entityTypeFilter;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private DateTime? _sinceDate = DateTime.Today.AddDays(-7);
    [ObservableProperty] private DateTime? _untilDate = DateTime.Today.AddDays(1);
    [ObservableProperty] private int _pageSize = 50;
    [ObservableProperty] private int _pageIndex;
    [ObservableProperty] private int _totalRows;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _hasNextPage;
    [ObservableProperty] private bool _hasPrevPage;

    public AuditLogViewerViewModel(
        AuditQueryUseCase useCase,
        ICurrentActorContext actor,
        ILogger<AuditLogViewerViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        await LoadActionsAsync();
        await SearchAsync();
    }

    private async Task LoadActionsAsync()
    {
        try
        {
            // Y-05: tenant-siz overload BLOKLANIB — aktorun cari scope-u ötürülür.
            var actions = await _useCase.AvailableActionsAsync(_actor.CurrentScope, _actor.ActorId);
            AvailableActions.Clear();
            AvailableActions.Add(string.Empty);
            foreach (var a in actions) AvailableActions.Add(a);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Audit action siyahısı alınmadı");
        }
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        PageIndex = 0;
        await FetchAsync();
    }

    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (!HasNextPage) return;
        PageIndex++;
        await FetchAsync();
    }

    [RelayCommand]
    private async Task PrevPageAsync()
    {
        if (PageIndex <= 0) return;
        PageIndex--;
        await FetchAsync();
    }

    private async Task FetchAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Audit sətirləri gətirilir…";
            var filter = new AuditFilter(
                Action: string.IsNullOrWhiteSpace(ActionFilter) ? null : ActionFilter,
                EntityType: string.IsNullOrWhiteSpace(EntityTypeFilter) ? null : EntityTypeFilter,
                Since: SinceDate is DateTime s ? new DateTimeOffset(s.ToUniversalTime(), TimeSpan.Zero) : null,
                Until: UntilDate is DateTime u ? new DateTimeOffset(u.ToUniversalTime(), TimeSpan.Zero) : null,
                Search: SearchText ?? string.Empty,
                Limit: Math.Max(10, Math.Min(500, PageSize)),
                Offset: PageIndex * Math.Max(10, Math.Min(500, PageSize)));

            var result = await _useCase.SearchAsync(_actor.CurrentScope, _actor.ActorId, filter);
            Rows.Clear();
            switch (result.Outcome)
            {
                case AuditQueryOutcome.Ok when result.Page is not null:
                    foreach (var e in result.Page.Entries) Rows.Add(new AuditRow(e));
                    TotalRows = result.Page.Total;
                    HasNextPage = result.Page.HasMore;
                    HasPrevPage = PageIndex > 0;
                    var shown = filter.Offset + result.Page.Entries.Count;
                    StatusMessage = $"{shown}/{TotalRows} sətir göstərilir.";
                    break;
                case AuditQueryOutcome.Denied:
                    StatusMessage = "İcazə yoxdur — «can_view_audit_logs» tələb olunur.";
                    TotalRows = 0; HasNextPage = false; HasPrevPage = false;
                    break;
                case AuditQueryOutcome.UntrustedClock:
                    StatusMessage = "Server saatı etibarsız — sorğu ləğv edildi.";
                    TotalRows = 0; HasNextPage = false; HasPrevPage = false;
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Audit log sorğusu uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }
}

public sealed class AuditRow
{
    public AuditRow(AuditEntry e)
    {
        Entry = e;
        WhenText = e.OccurredAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
        ActorShort = e.ActorId is Guid a ? a.ToString("N")[..8] : "—";
        EntityShort = e.EntityId is null ? "—" : (e.EntityId.Length > 10 ? e.EntityId[..10] + "…" : e.EntityId);
    }
    public AuditEntry Entry { get; }
    public string WhenText { get; }
    public string ActorShort { get; }
    public string EntityShort { get; }
    public bool HasDiff => Entry.HasStateDiff;
}
