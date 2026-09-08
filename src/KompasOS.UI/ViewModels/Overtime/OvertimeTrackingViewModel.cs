using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Overtime;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Overtime;

/// <summary>
/// SPEC v2 Faza 6 — Norma üstü iş saatlarının izlənməsi ekranı.
/// <see cref="OvertimeTrackingUseCase"/>: OXU CanViewEmployeeReports icazəsi tələb edir;
/// YAZMA (yenidən hesabla) planlaşdırılmış işdir, aktor yoxdur.
/// </summary>
public partial class OvertimeTrackingViewModel : ObservableObject
{
    private readonly OvertimeTrackingUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<OvertimeTrackingViewModel> _log;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    [ObservableProperty] private Guid _storeId;
    [ObservableProperty] private DateTime _startDate = DateTime.Today.AddDays(-13);
    [ObservableProperty] private DateTime _endDate = DateTime.Today;
    [ObservableProperty] private DateTime _recalcDate = DateTime.Today.AddDays(-1);
    [ObservableProperty] private decimal _dailyNormHours = OvertimeTrackingUseCase.DefaultDailyNormHours;
    [ObservableProperty] private decimal _weeklyNormHours = OvertimeTrackingUseCase.DefaultWeeklyNormHours;
    [ObservableProperty] private decimal _notifyThresholdHours = OvertimeTrackingUseCase.DefaultNotifyThresholdHours;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private decimal _totalOvertime;
    [ObservableProperty] private int _employeesWithOvertime;
    [ObservableProperty] private bool _lastRunNotified;

    public ObservableCollection<OvertimeRow> Rows { get; } = new();

    public OvertimeTrackingViewModel(
        OvertimeTrackingUseCase useCase,
        ICurrentActorContext actor,
        ILogger<OvertimeTrackingViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public Task LoadAsync() => LoadPeriodAsync();

    [RelayCommand]
    private async Task LoadPeriodAsync()
    {
        if (EndDate < StartDate)
        {
            StatusMessage = "Bitmə tarixi başlanğıcdan əvvəl ola bilməz.";
            return;
        }
        try
        {
            IsBusy = true;
            StatusMessage = "Norma üstü sətirlər gətirilir…";
            var start = DateOnly.FromDateTime(StartDate);
            var end = DateOnly.FromDateTime(EndDate);
            var list = await _useCase.OvertimeForPeriodAsync(ScopeTenantId, _actor.ActorId, start, end);
            Rows.Clear();
            foreach (var r in list.OrderByDescending(r => r.WorkDate).ThenByDescending(r => r.HoursOverNorm))
                Rows.Add(new OvertimeRow(r));

            TotalOvertime = Math.Round(Rows.Sum(r => r.Record.HoursOverNorm), 2);
            EmployeesWithOvertime = Rows.Where(r => r.Record.HasOvertime)
                .Select(r => r.Record.EmployeeId).Distinct().Count();
            StatusMessage = $"{Rows.Count} sətir, cəmi {TotalOvertime} saat, {EmployeesWithOvertime} işçi.";
        }
        catch (UnauthorizedAccessException uex)
        {
            StatusMessage = uex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Overtime siyahısı alınmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RecalculateDayAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Seçilmiş gün üçün yenidən hesablanır…";
            var workDate = DateOnly.FromDateTime(RecalcDate);
            var report = await _useCase.RecordForDayAsync(
                ScopeTenantId, StoreId, workDate,
                DailyNormHours, WeeklyNormHours, NotifyThresholdHours);
            LastRunNotified = report.Notified;
            StatusMessage = $"{workDate:dd.MM.yyyy}: {report.Records.Count} sətir, " +
                            $"cəmi {report.TotalOverNorm:0.##} saat norma üstü" +
                            (report.Notified ? " — bildiriş göndərildi." : ".");
            await LoadPeriodAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Overtime yenidən hesablanmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }
}

public sealed class OvertimeRow
{
    public OvertimeRow(OvertimeRecord r)
    {
        Record = r;
        WorkDateText = r.WorkDate.ToString("dd.MM.yyyy");
        EmployeeShort = r.EmployeeId.ToString("N")[..8];
        NormText = r.NormHours.ToString("0.##");
        ActualText = r.ActualHours.ToString("0.##");
        OverText = r.HoursOverNorm.ToString("0.##");
        HasOvertime = r.HasOvertime;
        SourceText = r.Source == OvertimeSource.AutoAttendance ? "Auto" : "Manual";
    }

    public OvertimeRecord Record { get; }
    public string WorkDateText { get; }
    public string EmployeeShort { get; }
    public string NormText { get; }
    public string ActualText { get; }
    public string OverText { get; }
    public bool HasOvertime { get; }
    public string SourceText { get; }
}
