using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Analytics;

/// <summary>
/// İŞDƏN ÇIXMA RİSKİ — işçi üzrə risk balları (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="AttritionRiskUseCase"/>, hesablama alqoritmi, Postgres
/// anbarı və bildiriş zənciri tam yazılmışdı — lakin nə onu işə salan bir ekran, nə də
/// <c>can_view_attrition_risk</c> bayrağına baxan bir sətir vardı. Yəni HR balları heç vaxt
/// görmürdü və hesablama yalnız başqa bir axın onu təsadüfən çağırsaydı işləyərdi.
/// </para>
///
/// <para>
/// <b>Niyə «yenidən hesabla» düyməsi var:</b> ballar bir anın şəklidir (<c>score_date</c>).
/// Ekran onları YALNIZ oxusaydı, ilk açılışda boş görünərdi və istifadəçi səbəbini tapa
/// bilməzdi — «heç kim riskli deyil» ilə «heç vaxt hesablanmayıb» qarışardı.
/// </para>
/// </summary>
public partial class AttritionRiskViewModel : ObservableObject
{
    /// <summary>
    /// <b>FALLBACK</b> — həqiqi mənbə <c>system_limits.ATTRITION_HIGH_RISK_THRESHOLD</c>.
    /// Bal 0–100 şkalasındadır; anbarın öz defoltu da 60-dır, ona görə eyni dəyər seçilib:
    /// ekranın «yüksək» sözü bildiriş göndərilən həddlə EYNİ olmalıdır, əks halda HR siyahıda
    /// «normal» görünən işçi üçün xəbərdarlıq alardı.
    /// </summary>
    public const int FallbackHighRiskThreshold = 60;

    private readonly AttritionRiskUseCase _attrition;
    private readonly IEmployeeDirectory _employees;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<AttritionRiskViewModel> _log;
    private readonly ISystemLimits? _limits;

    /// <summary>Cari hədd — limitlərdən oxunur, oxunmasa fallback qalır.</summary>
    private int _highRiskThreshold = FallbackHighRiskThreshold;

    public ObservableCollection<AttritionRowViewModel> Scores { get; } = new();

    [ObservableProperty] private AttritionRowViewModel? _selectedScore;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _highRiskCount;

    public AttritionRiskViewModel(
        AttritionRiskUseCase attrition,
        IEmployeeDirectory employees,
        ICurrentActorContext actor,
        ILogger<AttritionRiskViewModel> log,
        ISystemLimits? limits = null)
    {
        _attrition = attrition ?? throw new ArgumentNullException(nameof(attrition));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _limits = limits;
    }

    private async Task RefreshThresholdAsync(TenantScope scope)
    {
        if (_limits is null) return;
        try
        {
            var raw = await _limits
                .GetIntAsync(scope, SystemLimitKey.AttritionHighRiskThreshold).ConfigureAwait(true);
            // 1–100: sıfır bütün işçiləri «yüksək risk» edərdi, 100-dən yuxarısı isə heç birini.
            if (raw is > 0 and <= 100) _highRiskThreshold = raw;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "ATTRITION_THRESHOLD_FALLBACK");
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Risk balları bir şirkətin göstəricisidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            await RefreshThresholdAsync(scope).ConfigureAwait(true);

            var names = await ResolveNamesAsync(scope).ConfigureAwait(true);
            var rows = await _attrition.ListScoresAsync(scope, _actor.ActorId).ConfigureAwait(true);

            Scores.Clear();
            foreach (var s in rows.OrderByDescending(s => s.Score))
            {
                Scores.Add(new AttritionRowViewModel(
                    s, names.TryGetValue(s.EmployeeId, out var n) ? n : "—", _highRiskThreshold));
            }

            HighRiskCount = Scores.Count(s => s.IsHighRisk);
            StatusMessage = Scores.Count == 0
                ? "Hələ heç bir bal hesablanmayıb — «Yenidən hesabla» düyməsini basın."
                : $"{Scores.Count} işçi — {HighRiskCount} yüksək riskli.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu ekran üçün `can_view_attrition_risk` icazəsi tələb olunur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ATTRITION_LOAD_FAILED");
            StatusMessage = "Ballar yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public async Task RecalculateAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Root sessiyasında hesablama aparıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Hesablanır…";

            var report = await _attrition.RecalculateAllAsync(scope, _actor.ActorId).ConfigureAwait(true);

            // Hesabatın rəqəmləri OLDUĞU KİMİ göstərilir: «bitdi» yazmaq neçə işçinin
            // yeniləndiyini və neçə bildirişin getdiyini gizlədərdi.
            StatusMessage =
                $"Hesablandı: {report.EmployeesUpdated} işçi, {report.HighRiskCount} yüksək risk, " +
                $"{report.NotificationsSent} bildiriş ({report.WindowMonths} aylıq pəncərə).";

            await LoadAsync().ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu əməliyyat üçün `can_view_attrition_risk` icazəsi tələb olunur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ATTRITION_RECALC_FAILED");
            StatusMessage = "Hesablama alınmadı — jurnala baxın.";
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
            // Ad çözülməsə siyahı YENƏ göstərilir — riskli işçini gizlətmək daha pisdir.
            _log.LogDebug(ex, "ATTRITION_NAME_RESOLVE_FAILED");
        }
        return map;
    }
}

/// <summary>Bir işçinin risk sətri — bal və ona ən çox təsir edən amillər.</summary>
public sealed class AttritionRowViewModel
{
    public AttritionRowViewModel(AttritionRiskScore score, string employeeName, int highRiskThreshold)
    {
        EmployeeName = employeeName;
        HighRiskThreshold = highRiskThreshold;
        Score = score.Score;
        ScoreDate = score.ScoreDate;
        CalculatedAt = score.CalculatedAt;

        // Amillər BALA TÖHFƏSİNƏ görə azalan sırada göstərilir: siyahının başı «niyə riskli?»
        // sualının cavabıdır. Hamısını göstərmək sətri oxunmaz edərdi.
        TopFactors = string.Join(
            ", ",
            score.Factors
                .OrderByDescending(f => f.Points)
                .Take(3)
                .Select(f => $"{f.ExplanationAz} (+{f.Points})"));
    }

    public string EmployeeName { get; }
    public double Score { get; }
    public DateOnly ScoreDate { get; }
    public DateTimeOffset CalculatedAt { get; }
    public string TopFactors { get; }

    /// <summary>Hədd sətrə ötürülür, sinifdə SABİT deyil — mənbə <c>system_limits</c>-dir.</summary>
    public int HighRiskThreshold { get; }

    public bool IsHighRisk => Score >= HighRiskThreshold;

    public string ScoreText => Score.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    public string ScoreDateText => ScoreDate.ToString("dd.MM.yyyy");
    public string RiskAz => IsHighRisk ? "Yüksək" : "Normal";
}
