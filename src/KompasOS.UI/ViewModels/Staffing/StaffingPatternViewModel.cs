using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.UseCases;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace KompasOS.UI.ViewModels.Staffing;

/// <summary>
/// SPEC v2 Faza 6 — Kadr nümunəsi (həftə-günü ortalarına əsaslanan təklif).
/// <para>
/// <b>Bloklamır:</b> heç bir səlahiyyət yoxlaması yoxdur (use case başlığına bax) — matrisin
/// öz görünmə scope-u qapı işi görür. Boş nəticə hesabat yazmır, sadəcə «zəif siqnal» göstərir.
/// </para>
/// </summary>
public partial class StaffingPatternViewModel : ObservableObject
{
    private static readonly string[] IsoWeekdayNames =
    {
        "B.e.", "Ç. ax.", "Çərş.", "C. ax.", "Cümə", "Şənbə", "Bazar",
    };

    private readonly StaffingPatternUseCase _useCase;
    private readonly ILogger<StaffingPatternViewModel> _log;

    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    [ObservableProperty] private Guid _storeId;
    [ObservableProperty] private int _basedOnWeeks = 8;
    [ObservableProperty] private ISeries[] _series = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] _xAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] _yAxes = Array.Empty<Axis>();
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _errorMessage;

    public ObservableCollection<StaffingRow> Rows { get; } = new();

    public StaffingPatternViewModel(
        StaffingPatternUseCase useCase,
        ILogger<StaffingPatternViewModel> log)
    {
        _useCase = useCase;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            ErrorMessage = null;

            var suggestions = await _useCase.SuggestionsForAsync(ScopeTenantId, StoreId);
            Rows.Clear();
            foreach (var s in suggestions)
                Rows.Add(new StaffingRow(s.IsoWeekday, WeekdayName(s.IsoWeekday),
                    s.AvgHistoricalHeadcount, s.CampaignAdjustedHeadcount, s.BasedOnWeeks, s.CalculatedAt));

            RebuildChart(suggestions);
            IsEmpty = Rows.Count == 0;
            StatusMessage = IsEmpty
                ? "Bu mağaza üçün hələ tarixi nümunə hesablanmayıb — «Yenidən hesabla» düyməsinə basın."
                : $"{Rows.Count} həftə günü üçün orta göstərici mövcuddur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kadr nümunəsi yüklənmədi");
            ErrorMessage = $"Yükləmə xətası: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RecalculateAsync()
    {
        if (BasedOnWeeks <= 0) BasedOnWeeks = 8;
        try
        {
            IsBusy = true;
            ErrorMessage = null;
            var report = await _useCase.RecalculateForStoreAsync(ScopeTenantId, StoreId, BasedOnWeeks);
            StatusMessage = $"Yeniləndi: {report.WeekdaysUpdated} həftə günü ({report.ObservedDays} müşahidə günü, " +
                            $"pəncərə {report.Since:dd.MM}–{report.Until:dd.MM}).";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kadr nümunəsi yenidən hesablanmadı");
            ErrorMessage = $"Hesablama xətası: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private void RebuildChart(IReadOnlyList<KompasOS.Core.Domain.Staffing.StaffingPatternSuggestion> suggestions)
    {
        if (suggestions.Count == 0)
        {
            Series = Array.Empty<ISeries>();
            return;
        }
        var byDay = new decimal[7];
        foreach (var s in suggestions)
            byDay[s.IsoWeekday - 1] = s.CampaignAdjustedHeadcount ?? s.AvgHistoricalHeadcount;

        Series = new ISeries[]
        {
            new ColumnSeries<double>
            {
                Name = "Orta işçi sayı",
                Values = byDay.Select(v => (double)v).ToArray(),
                Fill = new SolidColorPaint(SKColor.Parse("#F5A623")),
            },
        };
        XAxes = new[]
        {
            new Axis
            {
                Labels = IsoWeekdayNames,
                TextSize = 12,
                LabelsPaint = new SolidColorPaint(SKColors.Gray),
            },
        };
        YAxes = new[]
        {
            new Axis { MinLimit = 0, TextSize = 12, LabelsPaint = new SolidColorPaint(SKColors.Gray) },
        };
    }

    private static string WeekdayName(int isoWeekday) =>
        isoWeekday is >= 1 and <= 7 ? IsoWeekdayNames[isoWeekday - 1] : $"?{isoWeekday}";
}

public sealed record StaffingRow(
    int IsoWeekday, string WeekdayName,
    decimal AvgHistoricalHeadcount, decimal? CampaignAdjustedHeadcount,
    int BasedOnWeeks, DateTimeOffset CalculatedAt)
{
    public string AvgText => AvgHistoricalHeadcount.ToString("0.##");
    public string CampaignText => CampaignAdjustedHeadcount?.ToString("0.##") ?? "—";
    public string CalculatedText => CalculatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}
