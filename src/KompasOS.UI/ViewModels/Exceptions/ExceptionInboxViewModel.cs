using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Exceptions;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Exceptions;

/// <summary>
/// İSTİSNA QUTUSU — avtomatik aşkarlanan qeyri-adi halların növbəsi (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ExceptionDetectionWorker</c> hər 15 dəqiqədən bir işləyir və
/// <c>kompasos.exceptions</c> cədvəlinə sətir yazır; <see cref="ExceptionEngineUseCase"/>-də
/// icazə qapısı (<c>can_view_exceptions</c>) da vardı — LAKİN həmin sətirləri göstərən ekran
/// YOX idi. Yəni sistem hər gün qeyri-adi halları aşkarlayıb bazaya yazırdı və heç kim
/// onlara baxmırdı.
/// </para>
///
/// <para>
/// <b>«Baxıldı» ilə «rədd edildi» FƏRQLİDİR:</b> birincisi «gördüm, real haldır» deməkdir,
/// ikincisi «yanlış həyəcan». Hər ikisi qeyd tələb edir — səbəbsiz bağlanmış istisna sonrakı
/// araşdırmada mənasız qalır. Bu, aqreqatın qaydasıdır və ekran onu təkrarlamır, sadəcə
/// əvvəlcədən xəbərdarlıq edir.
/// </para>
/// </summary>
public partial class ExceptionInboxViewModel : ObservableObject
{
    /// <summary>
    /// Bir səhifədə göstərilən istisna sayı. <b>Root parametri DEYİL</b> — ekranın sığdırma
    /// həddidir; sıralama ciddiliyə görədir, yəni ən vacib sətirlər onsuz da yuxarıdadır.
    /// </summary>
    public const int PageSize = 200;

    private readonly ExceptionEngineUseCase _exceptions;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ExceptionInboxViewModel> _log;

    public ObservableCollection<ExceptionRowViewModel> Items { get; } = new();

    /// <summary>Minimum ciddilik süzgəci — enum-dan törəyir, əl ilə yazılmır.</summary>
    public ObservableCollection<SeverityOption> Severities { get; } = new();

    [ObservableProperty] private ExceptionRowViewModel? _selectedItem;
    [ObservableProperty] private SeverityOption? _minSeverity;
    [ObservableProperty] private string _reviewNote = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Kritik sətirlərin sayı — başlıqdakı sayğac.</summary>
    [ObservableProperty] private int _criticalCount;

    public ExceptionInboxViewModel(
        ExceptionEngineUseCase exceptions,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<ExceptionInboxViewModel> log)
    {
        _exceptions = exceptions ?? throw new ArgumentNullException(nameof(exceptions));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _stores = stores ?? throw new ArgumentNullException(nameof(stores));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        foreach (var s in Enum.GetValues<ExceptionSeverity>()) Severities.Add(new SeverityOption(s));
        MinSeverity = Severities.FirstOrDefault();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "İstisna qutusu bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            var names = await ResolveNamesAsync(scope).ConfigureAwait(true);
            var storeNames = await ResolveStoreNamesAsync(scope).ConfigureAwait(true);

            var rows = await _exceptions.ListInboxAsync(
                scope.TenantId, MinSeverity?.Severity ?? ExceptionSeverity.Low, PageSize,
                _actor.ActorId).ConfigureAwait(true);

            Items.Clear();
            foreach (var r in rows.OrderByDescending(r => r.Severity).ThenByDescending(r => r.CreatedAt))
            {
                Items.Add(new ExceptionRowViewModel(
                    r,
                    names.TryGetValue(r.EmployeeId, out var n) ? n : "—",
                    storeNames.TryGetValue(r.StoreId, out var s) ? s : $"Filial-{r.StoreId.ToString()[..8]}"));
            }

            CriticalCount = Items.Count(i => i.Severity == ExceptionSeverity.Critical);

            // Use-case icazəsiz aktora BOŞ siyahı qaytarır (istisna atmır) — ona görə boş
            // nəticənin səbəbi icazədən AYRICA soruşulur. Əvvəl mətn hər iki ehtimalı birlikdə
            // yazırdı və texniki bayraq adını göstərirdi (canlı QA, 2026-09-26).
            StatusMessage = Items.Count > 0
                ? $"{Items.Count} açıq istisna — {CriticalCount} kritik."
                : _actor.HasPermission(Permission.CanViewExceptions)
                    ? "Açıq istisna yoxdur."
                    : "İstisnalara baxmaq səlahiyyətiniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "EXCEPTION_INBOX_LOAD_FAILED");
            StatusMessage = "İstisnalar yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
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
            // Ad çözülməsə siyahı YENƏ göstərilir — istisnanı gizlətmək daha pisdir.
            _log.LogDebug(ex, "EXCEPTION_NAME_RESOLVE_FAILED");
        }
        return map;
    }

    private async Task<Dictionary<Guid, string>> ResolveStoreNamesAsync(TenantScope scope)
    {
        try
        {
            return new Dictionary<Guid, string>(await _stores.ActiveStoresAsync(scope).ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "EXCEPTION_STORE_RESOLVE_FAILED");
            return new Dictionary<Guid, string>();
        }
    }

    // ─────────────── qərarlar ───────────────

    [RelayCommand]
    public Task MarkReviewedAsync() => DecideAsync(reviewed: true);

    [RelayCommand]
    public Task DismissAsync() => DecideAsync(reviewed: false);

    /// <summary>
    /// «Baxıldı» və «rədd edildi» EYNİ yoldan keçir — hər ikisi qeyd tələb edir və hər ikisi
    /// eyni nəticə kodlarını qaytarır. Ayrı-ayrı yazsaydıq, qeyd qaydası bir yerdə unudula bilərdi.
    /// </summary>
    private async Task DecideAsync(bool reviewed)
    {
        if (SelectedItem is not { } row)
        {
            StatusMessage = "Əvvəlcə istisna seçin.";
            return;
        }

        var note = ReviewNote.Trim();
        if (note.Length < ExceptionRecord.DefaultMinReviewNoteLength)
        {
            StatusMessage =
                $"Qeyd ən azı {ExceptionRecord.DefaultMinReviewNoteLength} simvol olmalıdır — " +
                "səbəbsiz bağlanmış istisna sonrakı araşdırmada mənasız qalır.";
            return;
        }

        try
        {
            IsBusy = true;

            var result = reviewed
                ? await _exceptions.MarkReviewedAsync(
                    _actor.CurrentScope.TenantId, row.Id, _actor.ActorId, note).ConfigureAwait(true)
                : await _exceptions.DismissAsync(
                    _actor.CurrentScope.TenantId, row.Id, _actor.ActorId, note).ConfigureAwait(true);

            StatusMessage = result.Outcome == ExceptionEngineOutcome.Ok
                ? (reviewed ? "İstisna «baxıldı» kimi bağlandı." : "İstisna yanlış həyəcan kimi rədd edildi.")
                : DescribeAz(result.Outcome);

            ReviewNote = string.Empty;
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "EXCEPTION_DECIDE_FAILED");
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    internal static string DescribeAz(ExceptionEngineOutcome outcome) => outcome switch
    {
        ExceptionEngineOutcome.Ok => "Tamamlandı.",
        ExceptionEngineOutcome.NotFound => "İstisna tapılmadı — başqası artıq bağlamış ola bilər.",
        ExceptionEngineOutcome.InvalidState => "İstisna artıq bağlanıb.",
        ExceptionEngineOutcome.InvalidInput => "Qeyd qəbul olunmadı — daha ətraflı yazın.",
        ExceptionEngineOutcome.UntrustedClock =>
            "Server saatı doğrulanmayıb — qərar yazılmadı.",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran susmamalıdır.
        _ => $"Nəticə: {outcome}",
    };

    public sealed record SeverityOption(ExceptionSeverity Severity)
    {
        public string LabelAz => Severity switch
        {
            ExceptionSeverity.Low => "Aşağı və yuxarı",
            ExceptionSeverity.Medium => "Orta və yuxarı",
            ExceptionSeverity.High => "Yüksək və yuxarı",
            ExceptionSeverity.Critical => "Yalnız kritik",
            _ => Severity.ToString(),
        };

        public override string ToString() => LabelAz;
    }
}

/// <summary>İstisnanın bir sətri.</summary>
public sealed class ExceptionRowViewModel
{
    public ExceptionRowViewModel(ExceptionRecord record, string employeeName, string storeName)
    {
        Id = record.Id;
        EmployeeName = employeeName;
        StoreName = storeName;
        Source = record.Source;
        Detail = record.Detail;
        Severity = record.Severity;
        Status = record.Status;
        CreatedAt = record.CreatedAt;
    }

    public Guid Id { get; }
    public string EmployeeName { get; }
    public string StoreName { get; }
    public string Source { get; }
    public string Detail { get; }
    public ExceptionSeverity Severity { get; }
    public ExceptionStatus Status { get; }
    public DateTimeOffset CreatedAt { get; }

    public string SeverityAz => Severity switch
    {
        ExceptionSeverity.Low => "Aşağı",
        ExceptionSeverity.Medium => "Orta",
        ExceptionSeverity.High => "Yüksək",
        ExceptionSeverity.Critical => "Kritik",
        _ => Severity.ToString(),
    };

    public string StatusAz => Status switch
    {
        ExceptionStatus.Open => "Açıq",
        ExceptionStatus.Reviewed => "Baxıldı",
        ExceptionStatus.Dismissed => "Rədd edildi",
        _ => Status.ToString(),
    };

    public string CreatedText => CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");

    /// <summary>Neçə gündür açıqdır — köhnəlmiş kritik istisna ən pis haldır.</summary>
    public int AgeDays => Math.Max(0, (int)(DateTimeOffset.UtcNow - CreatedAt).TotalDays);
}
