using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Analytics;

/// <summary>
/// DAVRANIŞ VƏ FIRILDAQ KONSOLU — cütlük korrelyasiyası + davranış bazası (#26).
///
/// <para>
/// <b>Nə sınmışdı:</b> üç use-case tam yazılmışdı — <see cref="PairCorrelationUseCase"/>
/// (eyni anda giriş edən cütlüklər = «dost kartı vurma»), <see cref="BehaviorBaselineUseCase"/>
/// (işçinin adi giriş vaxtı) və <see cref="FraudDetectionUseCase"/> (kollyuziya balı) —
/// hər üçü testlərlə örtülü və DI-da qeydiyyatlı idi, LAKİN heç birini çağıran ekran yox idi.
/// Yəni anti-fraud analitikası HEÇ VAXT işə düşmürdü.
/// </para>
///
/// <para>
/// <b>Niyə rol-əsaslı qapı (Root/CEO), bayraq DEYİL:</b> kataloqda bu analitikaya uyğun
/// bayraq YOXDUR. <c>can_view_operator_performance</c> adı ilə kamera operatorunun
/// performansına aiddir və sxemdə operator atribusiyası saxlanmır (bax
/// <c>face_verification_log</c> — orada yalnız yoxlanılan işçi var). Uyğun olmayan bayrağı
/// «yaxın mənalı» deyə istifadə etmək kataloqu yalançı edərdi.
/// </para>
///
/// <para>
/// <b>Kollyuziya balı «—» ola bilər:</b> <see cref="FraudDetectionUseCase.ScoreCollusionAsync"/>
/// davranış bazası olmayan işçi üçün <c>null</c> qaytarır. Ekran bunu SIFIR kimi göstərmir —
/// sıfır «əlaqə yoxdur» deməkdir, <c>null</c> isə «hələ hesablanmayıb». İkisini qarışdırmaq
/// təmiz görünən, əslində yoxlanmamış cütlük yaradardı.
/// </para>
/// </summary>
public partial class FraudConsoleViewModel : ObservableObject
{
    private readonly PairCorrelationUseCase _pairs;
    private readonly BehaviorBaselineUseCase _baselines;
    private readonly FraudDetectionUseCase _fraud;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FraudConsoleViewModel> _log;

    public ObservableCollection<PairRowViewModel> Pairs { get; } = new();

    [ObservableProperty] private PairRowViewModel? _selectedPair;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _collusionMessage;

    public FraudConsoleViewModel(
        PairCorrelationUseCase pairs,
        BehaviorBaselineUseCase baselines,
        FraudDetectionUseCase fraud,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<FraudConsoleViewModel> log)
    {
        _pairs = pairs ?? throw new ArgumentNullException(nameof(pairs));
        _baselines = baselines ?? throw new ArgumentNullException(nameof(baselines));
        _fraud = fraud ?? throw new ArgumentNullException(nameof(fraud));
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
            StatusMessage = "Analitika bir şirkətin məlumatıdır — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Cütlüklər hesablanır…";

            var names = await ResolveNamesAsync(scope).ConfigureAwait(true);
            var storeNames = await ResolveStoreNamesAsync(scope).ConfigureAwait(true);

            var findings = await _pairs.EvaluateAsync(scope.TenantId).ConfigureAwait(true);

            Pairs.Clear();
            foreach (var f in findings.OrderByDescending(f => f.SyncSharePercent))
            {
                Pairs.Add(new PairRowViewModel(
                    f,
                    names.TryGetValue(f.LeftEmployeeId, out var l) ? l : "—",
                    names.TryGetValue(f.RightEmployeeId, out var r) ? r : "—",
                    storeNames.TryGetValue(f.StoreId, out var s) ? s : $"Filial-{f.StoreId.ToString()[..8]}"));
            }

            StatusMessage = Pairs.Count == 0
                ? "Həddi keçən cütlük tapılmadı — bu, yaxşı nəticədir."
                : $"{Pairs.Count} cütlük həddi keçir.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "FRAUD_CONSOLE_LOAD_FAILED");
            StatusMessage = "Analitika yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Davranış bazasını yenidən hesablayır. Kollyuziya balı MƏHZ bu bazaya söykənir —
    /// hesablanmayıbsa bal <c>null</c> qalır və ekran «—» göstərir.
    /// </summary>
    [RelayCommand]
    public async Task RecalculateBaselineAsync()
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
            StatusMessage = "Davranış bazası hesablanır…";

            var report = await _baselines.RecalculateAllAsync(scope.TenantId).ConfigureAwait(true);

            // Rəqəmlər OLDUĞU KİMİ göstərilir — «bitdi» sözü neçə işçinin əhatə olunduğunu gizlədərdi.
            StatusMessage =
                $"Davranış bazası: {report.EmployeesUpdated} işçi, pəncərə {report.WindowDays} gün " +
                $"({report.Since:dd.MM} – {report.Until:dd.MM}).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BEHAVIOR_BASELINE_FAILED");
            StatusMessage = "Hesablama alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>Seçilmiş cütlük üçün kollyuziya balı.</summary>
    [RelayCommand]
    public async Task ScoreCollusionAsync()
    {
        if (SelectedPair is not { } pair)
        {
            CollusionMessage = "Əvvəlcə cütlük seçin.";
            return;
        }

        try
        {
            IsBusy = true;
            var score = await _fraud.ScoreCollusionAsync(
                _actor.CurrentStoreScope, pair.LeftId, pair.RightId).ConfigureAwait(true);

            // `null` SIFIR kimi göstərilmir — bax sinif başlığı.
            CollusionMessage = score is null
                ? "Bal hesablanmadı: bu cütlük üçün davranış bazası yoxdur. Əvvəlcə «Davranış bazasını hesabla»."
                : $"Korrelyasiya {score.Correlation:0.000}" +
                  (score.FlaggedForReview ? " — HƏDDƏN YUXARI, araşdırma tələb olunur." : " — hədd daxilində.");
        }
        catch (StoreScopeViolationException)
        {
            // Fırıldaq analitikası STRUKTUR olaraq AllStores tələb edir: mağaza kəsimli aktor
            // öz mağazasındakı cütlüyü «görməzdən gələ» bilərdi.
            CollusionMessage =
                "Fırıldaq analitikası yalnız bütün filiallara çıxışı olan aktor tərəfindən aparıla bilər.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "COLLUSION_SCORE_FAILED");
            CollusionMessage = "Bal hesablanmadı — jurnala baxın.";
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
            // Ad çözülməsə siyahı YENƏ göstərilir — şübhəli cütlüyü gizlətmək daha pisdir.
            _log.LogDebug(ex, "FRAUD_NAME_RESOLVE_FAILED");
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
            _log.LogDebug(ex, "FRAUD_STORE_RESOLVE_FAILED");
            return new Dictionary<Guid, string>();
        }
    }
}

/// <summary>Bir şübhəli cütlük.</summary>
public sealed class PairRowViewModel
{
    public PairRowViewModel(
        PairCorrelationFinding finding, string leftName, string rightName, string storeName)
    {
        LeftId = finding.LeftEmployeeId;
        RightId = finding.RightEmployeeId;
        LeftName = leftName;
        RightName = rightName;
        StoreName = storeName;
        SharedDays = finding.SharedDays;
        SyncDays = finding.SyncDays;
        SyncSharePercent = finding.SyncSharePercent;
        MedianGapMinutes = finding.MedianGapMinutes;
        ThresholdPercent = finding.ThresholdPercent;
    }

    public Guid LeftId { get; }
    public Guid RightId { get; }
    public string LeftName { get; }
    public string RightName { get; }
    public string StoreName { get; }
    public int SharedDays { get; }
    public int SyncDays { get; }
    public double SyncSharePercent { get; }
    public double MedianGapMinutes { get; }
    public int ThresholdPercent { get; }

    public string PairText => $"{LeftName} ↔ {RightName}";
    public string SyncShareText => $"{SyncSharePercent:0}% ({SyncDays}/{SharedDays})";

    /// <summary>
    /// Median fərq — «neçə dəqiqə ara ilə giriş edirlər». Faiz tək başına kifayət etmir:
    /// eyni növbədə işləyən iki nəfər onsuz da yaxın vaxtda gəlir; şübhəli olan ÇOX kiçik
    /// və SABİT fərqdir.
    /// </summary>
    public string MedianGapText => $"{MedianGapMinutes:0.0} dəq";
}
