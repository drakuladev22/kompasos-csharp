using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace KompasOS.UI.ViewModels.Master;

/// <summary>
/// SPEC bölmə 8 — Vendor tərəfli aqreqasiya edilmiş telemetriya dashboard-u.
/// <para>
/// <b>PII sıfırdır — kompilyasiya vaxtı təminatı:</b> bu VM YALNIZ <see cref="VendorTelemetry"/>
/// oxuyur, o da yalnız int sayğaclar açır (bax aqreqatın tip başlığı). Employee ID / ad / PIN
/// buradan ötürülə bilməz — kod belə cəhd etsə tip sistem imtina edir.
/// </para>
/// </summary>
public partial class VendorTelemetryDashboardViewModel : ObservableObject
{
    private readonly IVendorTelemetryRepository _repo;
    private readonly MasterLicensePanelUseCase _master;
    private readonly IMasterSession _session;
    private readonly ILogger<VendorTelemetryDashboardViewModel> _log;

    public ObservableCollection<TenantChoice> TenantChoices { get; } = new();

    /// <summary>Y-18 — tenant siyahısının nəsil sayğacı.</summary>
    private readonly LoadGeneration _tenantLoads = new();

    /// <summary>
    /// Y-18 — qrafik/aqreqat yükləməsi. İKİ mənbədən tetiklənir (tenant seçimi və dövr
    /// seçimi). Köhnəlmiş nəticə vendorun panelində BAŞQA müştərinin telemetriyasını cari
    /// müştərinin adı altında göstərərdi — bu, tenant izolyasiyasının görünən pozulmasıdır.
    /// </summary>
    private readonly LoadGeneration _chartLoads = new();
    public ObservableCollection<string> PeriodOptions { get; } = new() { "Son 7 gün", "Son 30 gün", "Son 90 gün" };

    [ObservableProperty] private TenantChoice? _selectedTenant;
    [ObservableProperty] private string _period = "Son 30 gün";
    [ObservableProperty] private ISeries[] _trendSeries = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] _xAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
    [ObservableProperty] private Axis[] _yAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();

    [ObservableProperty] private int _totalDau;
    [ObservableProperty] private int _totalFines;
    [ObservableProperty] private int _totalConflicts;
    [ObservableProperty] private int _totalCrashes;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string? _statusMessage;

    public VendorTelemetryDashboardViewModel(
        IVendorTelemetryRepository repo,
        MasterLicensePanelUseCase master,
        IMasterSession session,
        ILogger<VendorTelemetryDashboardViewModel> log)
    {
        _repo = repo;
        _master = master;
        _session = session;
        _log = log;
    }

    public async Task LoadAsync()
    {
        var load = _tenantLoads.Begin();
        if (_session.MasterActorId is not { } actor)
        {
            StatusMessage = "Master sessiyası tapılmadı.";
            return;
        }
        try
        {
            IsBusy = true;
            StatusMessage = "Tenant siyahısı oxunur…";
            var tenants = await _master.ListTenantsAsync(actor).ConfigureAwait(true);

            // Y-18: təkrar naviqasiya iki yükləmə başlada bilər — siyahını yalnız sonuncusu
            // doldurur, əks halda hər tenant seçimdə iki dəfə görünərdi.
            if (load.IsStale) return;

            TenantChoices.Clear();
            TenantChoices.Add(new TenantChoice(Guid.Empty, "— Bütün tenant-lar —"));
            foreach (var t in tenants)
                TenantChoices.Add(new TenantChoice(t.TenantId, t.TenantId.ToString("N")[..8]));
            SelectedTenant = TenantChoices[0];
            await RefreshChartAsync();
        }
        catch (UnauthorizedAccessException)
        {
            if (!load.IsStale) StatusMessage = "İcazə rədd edildi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Telemetriya yükləmə xətası");
            if (!load.IsStale) StatusMessage = "Xəta baş verdi (bax log).";
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    partial void OnSelectedTenantChanged(TenantChoice? value)
    {
        if (value is not null) _ = RefreshChartAsync();
    }

    partial void OnPeriodChanged(string value) => _ = RefreshChartAsync();

    [RelayCommand]
    private async Task RefreshAsync() => await RefreshChartAsync();

    private async Task RefreshChartAsync()
    {
        var load = _chartLoads.Begin();
        try
        {
            IsBusy = true;
            IsEmpty = false;
            var days = Period switch
            {
                "Son 7 gün" => 7,
                "Son 90 gün" => 90,
                _ => 30,
            };
            var since = DateTimeOffset.UtcNow.AddDays(-days);
            var tenantFilter = SelectedTenant?.Id ?? Guid.Empty;

            IReadOnlyList<VendorTelemetry> rows = tenantFilter == Guid.Empty
                ? await _repo.QueryAllTenantsAsync(since).ConfigureAwait(true)
                : await _repo.QueryAsync(tenantFilter, since).ConfigureAwait(true);

            // Y-18: gözləmə müddətində tenant/dövr dəyişibsə bu sətirlər BAŞQA seçimə aiddir.
            if (load.IsStale) return;

            if (rows.Count == 0)
            {
                TrendSeries = Array.Empty<ISeries>();
                XAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
                YAxes = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
                TotalDau = TotalFines = TotalConflicts = TotalCrashes = 0;
                IsEmpty = true;
                StatusMessage = "Bu pəncərədə telemetriya yoxdur.";
                return;
            }

            TotalDau = rows.Sum(r => r.DailyActiveUsers);
            TotalFines = rows.Sum(r => r.TotalFinesIssued);
            TotalConflicts = rows.Sum(r => r.SyncConflicts);
            TotalCrashes = rows.Sum(r => r.CrashCount);

            var ordered = rows.OrderBy(r => r.PeriodEnd).ToList();
            var labels = ordered.Select(r => r.PeriodEnd.LocalDateTime.ToString("MM-dd")).ToArray();
            var dau = ordered.Select(r => (double)r.DailyActiveUsers).ToArray();
            var fines = ordered.Select(r => (double)r.TotalFinesIssued).ToArray();
            var conflicts = ordered.Select(r => (double)r.SyncConflicts).ToArray();
            var crashes = ordered.Select(r => (double)r.CrashCount).ToArray();

            TrendSeries = new ISeries[]
            {
                new LineSeries<double> { Values = dau, Name = "DAU", Stroke = new SolidColorPaint(SKColor.Parse("#3FBF6E")) { StrokeThickness = 2 }, GeometrySize = 4, Fill = null },
                new LineSeries<double> { Values = fines, Name = "Cərimə", Stroke = new SolidColorPaint(SKColor.Parse("#DFFF4F")) { StrokeThickness = 2 }, GeometrySize = 4, Fill = null },
                new LineSeries<double> { Values = conflicts, Name = "Sync konflikt", Stroke = new SolidColorPaint(SKColor.Parse("#6BA6E8")) { StrokeThickness = 2 }, GeometrySize = 4, Fill = null },
                new LineSeries<double> { Values = crashes, Name = "Crash", Stroke = new SolidColorPaint(SKColor.Parse("#EF5A5A")) { StrokeThickness = 2 }, GeometrySize = 4, Fill = null },
            };
            XAxes = new[] { new Axis { Labels = labels, LabelsRotation = 30, TextSize = 11, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };
            YAxes = new[] { new Axis { MinLimit = 0, TextSize = 11, LabelsPaint = new SolidColorPaint(SKColors.Gray) } };
            StatusMessage = $"{rows.Count} sətir aqreqasiya edildi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Trend hesablanma xətası");
            if (!load.IsStale) StatusMessage = "Xəta: log-a baxın.";
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }
}

public sealed record TenantChoice(Guid Id, string Label)
{
    public override string ToString() => Label;
}
