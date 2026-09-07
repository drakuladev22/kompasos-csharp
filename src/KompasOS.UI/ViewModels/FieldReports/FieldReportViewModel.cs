using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.FieldReports;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FieldReports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.FieldReports;

/// <summary>
/// SAHƏ HESABATLARI — mağaza auditi və insident bildirişi (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> use-case, aqreqat və checklist məntiqi tam yazılmışdı, cədvəllər canlı
/// sxemdə vardı — lakin nə anbar implementasiyası, nə DI qeydiyyatı, nə də ekran mövcud idi.
/// Nəticədə <c>can_report_incident</c> və <c>can_conduct_store_audit</c> bayraqları
/// PRAKTİKADA heç nə etmirdi: insident bildirmək ümumiyyətlə mümkün deyildi.
/// </para>
///
/// <para>
/// <b>BİR ekran, İKİ şablon:</b> hesabatın növü (<c>type</c>) və kateqoriyası sərbəst mətn
/// sahəsidir və Root kataloqundan gəlir — ekran içində <c>if type == "STORE_AUDIT"</c>
/// yoxdur, çünki aqreqatın öz qaydası bunu qadağan edir (şablon fərqi datadadır, kodda yox).
/// </para>
/// </summary>
public partial class FieldReportViewModel : ObservableObject
{
    /// <summary>
    /// Bağlama qeydinin minimum uzunluğu — aqreqatın sxem döşəməsi ilə eynidir
    /// (<see cref="FieldReport.SchemaMinDetailLength"/>). <b>Root parametri DEYİL</b>: DB
    /// CHECK-i onsuz da bu həddi tətbiq edir, ekran yalnız onu əvvəlcədən xəbər verir.
    /// </summary>
    public const int MinNoteLength = FieldReport.SchemaMinDetailLength;

    private readonly FieldReportUseCase _reports;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FieldReportViewModel> _log;

    public ObservableCollection<FieldReportRowViewModel> Reports { get; } = new();
    public ObservableCollection<StoreFilterOption> Stores { get; } = new();

    [ObservableProperty] private FieldReportRowViewModel? _selectedReport;
    [ObservableProperty] private StoreFilterOption? _selectedStore;
    [ObservableProperty] private string _resolutionNote = string.Empty;
    [ObservableProperty] private bool _showClosed;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Açıq (bağlanmamış) hesabatların sayı — başlıqdakı sayğac.</summary>
    [ObservableProperty] private int _openCount;

    public FieldReportViewModel(
        FieldReportUseCase reports,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<FieldReportViewModel> log)
    {
        _reports = reports ?? throw new ArgumentNullException(nameof(reports));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _stores = stores ?? throw new ArgumentNullException(nameof(stores));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Sahə hesabatları bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);
            await ReloadAsync(scope).ConfigureAwait(true);

            StatusMessage = Reports.Count == 0
                ? (ShowClosed ? "Sahə hesabatı yoxdur." : "Açıq sahə hesabatı yoxdur.")
                : $"{Reports.Count} hesabat — {OpenCount} açıq.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu ekran üçün `can_conduct_store_audit` icazəsi tələb olunur.";
        }
        catch (NotSupportedException)
        {
            StatusMessage = "Bu quraşdırmada sahə hesabatı siyahısı dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "FIELD_REPORT_LOAD_FAILED");
            StatusMessage = "Hesabatlar yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadStoresAsync(TenantScope scope)
    {
        Stores.Add(new StoreFilterOption(null, "Bütün filiallar"));

        var storeScope = _actor.CurrentStoreScope;
        _storeNames.Clear();
        foreach (var kv in (await _stores.ActiveStoresAsync(scope).ConfigureAwait(true))
                 .OrderBy(k => k.Value, StringComparer.CurrentCulture))
        {
            _storeNames[kv.Key] = kv.Value;
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreFilterOption(kv.Key, kv.Value));
        }
        SelectedStore ??= Stores.FirstOrDefault();
    }

    private readonly Dictionary<Guid, string> _storeNames = new();

    private async Task ReloadAsync(TenantScope scope)
    {
        var rows = await _reports.ListAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
            SelectedStore?.Id, openOnly: !ShowClosed).ConfigureAwait(true);

        var names = await ResolveNamesAsync(scope).ConfigureAwait(true);

        Reports.Clear();
        foreach (var r in rows)
        {
            Reports.Add(new FieldReportRowViewModel(
                r,
                names.TryGetValue(r.ReportedBy, out var n) ? n : "—",
                _storeNames.TryGetValue(r.StoreId, out var s) ? s : $"Filial-{r.StoreId.ToString()[..8]}"));
        }

        OpenCount = Reports.Count(r => r.IsOpen);
    }

    private async Task<Dictionary<Guid, string>> ResolveNamesAsync(TenantScope scope)
    {
        var map = new Dictionary<Guid, string>();
        try
        {
            foreach (var e in await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                map[e.Id] = e.FullName;
        }
        catch (Exception ex)
        {
            // Ad çözülməsə siyahı YENƏ göstərilir — insidenti gizlətmək daha pisdir.
            _log.LogDebug(ex, "FIELD_REPORT_NAME_RESOLVE_FAILED");
        }
        return map;
    }

    // ─────────────── əməliyyatlar ───────────────

    [RelayCommand]
    public async Task StartProgressAsync()
    {
        if (SelectedReport is not { IsSubmitted: true } row)
        {
            StatusMessage = "İcraya götürmək üçün «Yeni» statusunda hesabat seçin.";
            return;
        }

        await RunAsync(
            () => _reports.StartProgressAsync(_actor.CurrentScope.TenantId, row.Id),
            okAz: "Hesabat icraya götürüldü.",
            logKey: "FIELD_REPORT_START_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public Task ResolveAsync() => CloseAsync(FieldReportStatus.Resolved, "həll edildi");

    [RelayCommand]
    public Task DismissAsync() => CloseAsync(FieldReportStatus.Dismissed, "rədd edildi");

    /// <summary>
    /// «Həll edildi» və «Rədd edildi» EYNİ yoldur — aqreqat ikisini də <c>Close</c> ilə qəbul
    /// edir və hər ikisi üçün qeyd MƏCBURİDİR. Ayrı-ayrı metod yazsaydıq, qeyd qaydası bir
    /// yerdə unudula bilərdi.
    /// </summary>
    private async Task CloseAsync(FieldReportStatus status, string verbAz)
    {
        if (SelectedReport is not { IsOpen: true } row)
        {
            StatusMessage = "Bağlamaq üçün açıq hesabat seçin.";
            return;
        }

        if (ResolutionNote.Trim().Length < MinNoteLength)
        {
            StatusMessage = $"Qərar qeydi ən azı {MinNoteLength} simvol olmalıdır.";
            return;
        }

        await RunAsync(
            () => _reports.CloseAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, status,
                _actor.ActorId, ResolutionNote.Trim()),
            okAz: $"Hesabat {verbAz}.",
            logKey: "FIELD_REPORT_CLOSE_FAILED").ConfigureAwait(true);

        ResolutionNote = string.Empty;
    }

    [RelayCommand]
    public async Task ToggleClosedAsync()
    {
        ShowClosed = !ShowClosed;
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task RunAsync(Func<Task<FieldReportResult>> action, string okAz, string logKey)
    {
        try
        {
            IsBusy = true;
            var result = await action().ConfigureAwait(true);
            StatusMessage = result.Outcome == FieldReportOutcome.Ok ? okAz : DescribeAz(result.Outcome);
            await ReloadAsync(_actor.CurrentScope).ConfigureAwait(true);
        }
        catch (StoreScopeViolationException)
        {
            StatusMessage = "Bu hesabat sizin mağaza kəsiminizdən kənardadır.";
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Key}", logKey);
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    internal static string DescribeAz(FieldReportOutcome outcome) => outcome switch
    {
        FieldReportOutcome.Ok => "Tamamlandı.",
        FieldReportOutcome.UntrustedClock =>
            "Server saatı doğrulanmayıb — qərar yazılmadı.",
        FieldReportOutcome.NotFound => "Hesabat tapılmadı — başqası artıq bağlamış ola bilər.",
        FieldReportOutcome.InvalidInput => "Hesabat məlumatı yararsızdır.",
        FieldReportOutcome.InvalidState => "Hesabat artıq bağlanıb və ya bu keçid mümkün deyil.",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran susmamalıdır.
        _ => $"Nəticə: {outcome}",
    };

    public sealed record StoreFilterOption(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}

/// <summary>Bir hesabat sətri — status və audit balı istifadəçi dilinə burada çevrilir.</summary>
public sealed class FieldReportRowViewModel
{
    public FieldReportRowViewModel(FieldReport report, string reporterName, string storeName)
    {
        Id = report.Id;
        ReporterName = reporterName;
        StoreName = storeName;
        ReportType = report.ReportType;
        Category = report.Category;
        Detail = report.Detail;
        Status = report.Status;
        PhotoCount = report.PhotoRefs.Count;
        CreatedAt = report.CreatedAt;
        ResolutionNote = report.ResolutionNote ?? string.Empty;
        AuditScore = report.AuditScore;
        BlockingFailures = report.BlockingFailures.Count;
    }

    public Guid Id { get; }
    public string ReporterName { get; }
    public string StoreName { get; }
    public string ReportType { get; }
    public string Category { get; }
    public string Detail { get; }
    public FieldReportStatus Status { get; }
    public int PhotoCount { get; }
    public DateTimeOffset CreatedAt { get; }
    public string ResolutionNote { get; }
    public double? AuditScore { get; }
    public int BlockingFailures { get; }

    public bool IsSubmitted => Status == FieldReportStatus.Submitted;
    public bool IsOpen => Status.IsOpen();

    public string StatusAz => Status switch
    {
        FieldReportStatus.Submitted => "Yeni",
        FieldReportStatus.InProgress => "İcrada",
        FieldReportStatus.Resolved => "Həll edildi",
        FieldReportStatus.Dismissed => "Rədd edildi",
        _ => Status.ToString(),
    };

    /// <summary>
    /// <c>null</c> → «—», SIFIR DEYİL: aqreqatın öz qaydasıdır — «0% keçdi» ilə «hələ heç nə
    /// yoxlanılmayıb» fərqli hallardır və qarışdırılsa audit nəticəsi yanlış oxunardı.
    /// </summary>
    public string AuditScoreText =>
        AuditScore is double v ? $"{v:0}%" : "—";

    public string CreatedText => CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
}
