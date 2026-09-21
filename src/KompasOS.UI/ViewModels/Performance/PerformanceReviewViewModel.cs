using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Performance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Performance;

/// <summary>
/// PERFORMANS QİYMƏTLƏNDİRMƏSİ — KPI bal formu və tarixçə (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="PerformanceReviewsUseCase"/>, KPI kataloqu, Postgres anbarı
/// və bildiriş portu tam yazılmışdı, lakin heç bir ekran onlara toxunmurdu və
/// <c>can_conduct_performance_review</c> bayrağı bütün kod bazasında BİR DƏFƏ də yoxlanmırdı.
/// Yəni qiymətləndirmə yalnız bazaya əl ilə sətir yazmaqla mümkün idi.
/// </para>
///
/// <para>
/// <b>İki qat qoruma (dəyişmədi):</b> Strict Hierarchy Guard — aktor hədəfdən CİDDİ şəkildə
/// yuxarı olmalıdır — və öz-özünü qiymətləndirmə qadağası use-case-dədir. Ekran onları
/// təkrarlamır; yalnız namizəd siyahısını əvvəlcədən süzür ki, istifadəçi «icazə yoxdur»
/// divarına çırpılmasın.
/// </para>
/// </summary>
public partial class PerformanceReviewViewModel : ObservableObject
{
    /// <summary>
    /// Dövr formatı — <c>YYYY-Qn</c> (rüb). <b>Root parametri DEYİL</b>: dövrün özü
    /// qiymətləndirmənin KİMLİYİDİR (<c>(employee_id, period)</c> unikal cütü) və formatın
    /// dəyişməsi köhnə sətirlərlə uyğunsuzluq yaradardı.
    /// </summary>
    public const string PeriodFormatHintAz = "YYYY-Qn (məsələn 2026-Q1)";

    private readonly PerformanceReviewsUseCase _reviews;
    private readonly IKpiCatalogProvider _catalog;
    private readonly IEmployeeDirectory _employees;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PerformanceReviewViewModel> _log;

    public ObservableCollection<EmployeeOption> Candidates { get; } = new();
    public ObservableCollection<KpiRatingViewModel> Kpis { get; } = new();
    public ObservableCollection<ReviewHistoryRow> History { get; } = new();

    [ObservableProperty] private EmployeeOption? _selectedEmployee;
    [ObservableProperty] private string _period = DefaultPeriod();
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public PerformanceReviewViewModel(
        PerformanceReviewsUseCase reviews,
        IKpiCatalogProvider catalog,
        IEmployeeDirectory employees,
        ICurrentActorContext actor,
        ILogger<PerformanceReviewViewModel> log)
    {
        _reviews = reviews ?? throw new ArgumentNullException(nameof(reviews));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Cari rübü qaytarır — forma boş açılmasın deyə.</summary>
    internal static string DefaultPeriod()
    {
        var today = DateTime.Today;
        var quarter = (today.Month - 1) / 3 + 1;
        return $"{today.Year:D4}-Q{quarter}";
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Qiymətləndirmə bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            await LoadCandidatesAsync(scope).ConfigureAwait(true);
            await LoadKpisAsync(scope).ConfigureAwait(true);

            StatusMessage = Kpis.Count == 0
                ? "KPI kataloqu boşdur — Root paneldə KPI təyin edilməlidir."
                : $"{Candidates.Count} işçi, {Kpis.Count} KPI.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PERFORMANCE_LOAD_FAILED");
            StatusMessage = "Ekran yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadCandidatesAsync(TenantScope scope)
    {
        Candidates.Clear();
        var storeScope = _actor.CurrentStoreScope;

        foreach (var e in (await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                 .OrderBy(e => e.FullName, StringComparer.CurrentCulture))
        {
            // Öz-özünü qiymətləndirmə use-case-də QADAĞANDIR — siyahıdan da çıxarılır ki,
            // istifadəçi seçib «icazə yoxdur» xətası almasın.
            if (e.Id == _actor.ActorId) continue;

            // Strict Hierarchy Guard-ın ekran-tərəfi güzgüsü: yalnız CİDDİ şəkildə aşağı rol.
            // Qərar use-case-dədir; bu, sadəcə boş yerə seçim təklif etməmək üçündür.
            if ((int)e.Role <= (int)_actor.ActorRole) continue;

            if (e.StoreId is Guid sid && !storeScope.CoversStore(sid)) continue;

            Candidates.Add(new EmployeeOption(e.Id, e.FullName, RoleDisplayName.ForEmployee(e.Position, e.Role)));
        }

        SelectedEmployee ??= Candidates.FirstOrDefault();
    }

    private async Task LoadKpisAsync(TenantScope scope)
    {
        Kpis.Clear();
        foreach (var k in await _catalog.GetKpiCatalogAsync(scope.TenantId).ConfigureAwait(true))
            Kpis.Add(new KpiRatingViewModel(k.Code, k.LabelAz));
    }

    [RelayCommand]
    public async Task LoadHistoryAsync()
    {
        if (SelectedEmployee is not { } employee)
        {
            StatusMessage = "Əvvəlcə işçi seçin.";
            return;
        }

        try
        {
            IsBusy = true;
            var rows = await _reviews.ListForEmployeeAsync(
                _actor.CurrentScope.TenantId, _actor.ActorId, employee.Id).ConfigureAwait(true);

            History.Clear();
            foreach (var r in rows.OrderByDescending(r => r.Period, StringComparer.Ordinal))
                History.Add(new ReviewHistoryRow(r));

            StatusMessage = History.Count == 0
                ? $"{employee.FullName} üçün qiymətləndirmə tarixçəsi yoxdur."
                : $"{employee.FullName}: {History.Count} dövr.";
        }
        catch (UnauthorizedAccessException ex)
        {
            // Mesaj use-case-dən gəlir və Azərbaycancadır (iyerarxiya izahı) — olduğu kimi göstərilir.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PERFORMANCE_HISTORY_FAILED");
            StatusMessage = "Tarixçə yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public async Task SubmitAsync()
    {
        if (SelectedEmployee is not { } employee)
        {
            StatusMessage = "Əvvəlcə işçi seçin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Period))
        {
            StatusMessage = $"Dövr boş ola bilməz — format: {PeriodFormatHintAz}.";
            return;
        }

        var ratings = Kpis
            .Where(k => k.Score is >= PerformanceReview.KpiScoreMin and <= PerformanceReview.KpiScoreMax)
            .ToDictionary(k => k.Code, k => k.Score, StringComparer.Ordinal);

        if (ratings.Count == 0)
        {
            // Boş formu göndərmək «0 bal» kimi yazılsaydı, işçi heç vaxt verilməmiş qiymətlə
            // qeyd olunardı — ona görə açıq xəbərdarlıq.
            StatusMessage =
                $"Ən azı bir KPI üçün {PerformanceReview.KpiScoreMin}–{PerformanceReview.KpiScoreMax} " +
                "aralığında bal verin.";
            return;
        }

        try
        {
            IsBusy = true;
            var review = await _reviews.SubmitReviewAsync(
                _actor.CurrentScope.TenantId, _actor.ActorId, employee.Id, Period.Trim(),
                ratings, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim()).ConfigureAwait(true);

            StatusMessage =
                $"{employee.FullName} — {review.Period}: yazıldı (ümumi bal {review.OverallScore:0.00}).";
            await LoadHistoryAsync().ConfigureAwait(true);
        }
        catch (SelfReviewNotAllowedException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            // «Tanınan KPI yoxdur» / «server vaxtı doğrulanmayıb» — hər ikisi istifadəçi dilində.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PERFORMANCE_SUBMIT_FAILED");
            StatusMessage = "Qiymətləndirmə yazılmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    public sealed record EmployeeOption(Guid Id, string FullName, string PositionAz)
    {
        public override string ToString() => $"{FullName} — {PositionAz}";
    }
}

/// <summary>Bir KPI sətri — kod, etiket və 1–5 bal.</summary>
public partial class KpiRatingViewModel : ObservableObject
{
    public KpiRatingViewModel(string code, string labelAz)
    {
        Code = code;
        LabelAz = labelAz;
    }

    public string Code { get; }
    public string LabelAz { get; }

    /// <summary>
    /// <c>0</c> = «bal verilməyib». Sıfır QƏSDƏN icazəli aralıqdan kənardadır: forma açılanda
    /// hər KPI-yə avtomatik 1 bal yazılsaydı, qiymətləndirən heç nəyə toxunmadan ən aşağı
    /// qiyməti göndərə bilərdi.
    /// </summary>
    [ObservableProperty] private int _score;
}

/// <summary>Tarixçə sətri.</summary>
public sealed class ReviewHistoryRow
{
    public ReviewHistoryRow(PerformanceReview review)
    {
        Period = review.Period;
        OverallScore = review.OverallScore;
        Notes = review.Notes ?? string.Empty;
        UpdatedAt = review.UpdatedAt;
        RatingSummary = string.Join(", ", review.Ratings.Select(r => $"{r.Key}: {r.Value}"));
    }

    public string Period { get; }
    public decimal OverallScore { get; }
    public string Notes { get; }
    public DateTimeOffset UpdatedAt { get; }
    public string RatingSummary { get; }

    public string OverallText => OverallScore.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    public string UpdatedText => UpdatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");
}
