using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC V2 — Benchmark Dashboard genişləndirməsi (rol dağılımı, aktiv işçi sayı).
/// LiveChartsCore ilə sadə pie + column chart.
/// </summary>
public partial class AnalyticsViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _dir;
    private readonly ICurrentActorContext _actor;

    [ObservableProperty] private ISeries[] _roleSeries = System.Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] _xAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private Axis[] _yAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private bool _isEmpty;

    public AnalyticsViewModel(IEmployeeDirectory dir, ICurrentActorContext actor)
    {
        _dir = dir;
        _actor = actor;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            ErrorMessage = null;
            IsEmpty = false;
            Summary = "Yüklənir…";

            // Aktorun GÖRDÜYÜ işçilər — mağaza meneceri öz filialını sayır (bax `VisibleEmployees`;
            // əvvəl burada şirkətin bütün işçiləri və rol tərkibi göstərilirdi).
            var emps = await VisibleEmployees.ListAsync(_dir, _actor);

            if (emps.Count == 0)
            {
                IsEmpty = true;
                Summary = "Aktiv işçi tapılmadı.";
                RoleSeries = System.Array.Empty<ISeries>();
                return;
            }

            // Rol üzrə qruplama
            var byRole = emps
                .GroupBy(e => e.Role)
                .OrderBy(g => (int)g.Key)
                .ToList();

            var labels = byRole.Select(g => g.Key.ToString()).ToArray();
            var counts = byRole.Select(g => (double)g.Count()).ToArray();

            RoleSeries = new ISeries[]
            {
                new ColumnSeries<double>
                {
                    Values = counts,
                    Fill = new SolidColorPaint(SKColor.Parse("#DFFF4F")),
                    Name = "Aktiv işçi sayı"
                }
            };
            XAxes = new[] { new Axis { Labels = labels, LabelsRotation = 20, TextSize = 12, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };
            YAxes = new[] { new Axis { MinLimit = 0, TextSize = 12, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };

            Summary = $"Cəmi {emps.Count} aktiv işçi, {byRole.Count} fərqli rol.";
        }
        catch (Exception ex)
        {
            ErrorMessage = UserFacingError.Describe(ex, "Analitika yüklənə bilmədi");
            Summary = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
