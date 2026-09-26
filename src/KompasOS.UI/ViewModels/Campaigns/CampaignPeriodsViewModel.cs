using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Campaigns;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Campaigns;

/// <summary>
/// SPEC v2 Faza 6.4 — kampaniya dövrləri idarəetməsi.
/// <para>
/// <b>Qapı — <see cref="Permission.CanManageCampaignPeriods"/>:</b> siyahı da eyni flag
/// arxasındadır (kampaniya planı həssas HR məlumatıdır). Root/CEO defolt daşıyır.
/// </para>
/// <para>
/// <b>Silmə YOX:</b> «Sona çatdır» (Deactivate) — keçmiş kampaniyaya bağlı xallar/statistika
/// audit-də qorunmalıdır. Tarix yoxlamaları domen aqreqatında icra olunur (bax
/// <see cref="CampaignPeriod"/>).
/// </para>
/// </summary>
public partial class CampaignPeriodsViewModel : ObservableObject
{
    private readonly CampaignPeriodsUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<CampaignPeriodsViewModel> _log;

    public ObservableCollection<CampaignPeriodRowViewModel> Periods { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private DateTime? _newStartDate = DateTime.Today;
    [ObservableProperty] private DateTime? _newEndDate = DateTime.Today.AddDays(30);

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

    public bool CanManage =>
        _actor.HasPermission(Permission.CanManageCampaignPeriods);

    public CampaignPeriodsViewModel(
        CampaignPeriodsUseCase uc,
        ICurrentActorContext actor,
        ILogger<CampaignPeriodsViewModel> log)
    {
        _uc = uc; _actor = actor; _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Kampaniyalar yüklənir…";
            Periods.Clear();

            if (!CanManage)
            {
                StatusMessage = "«Kampaniya dövrlərini idarə et» səlahiyyəti yoxdur.";
                return;
            }

            var list = await _uc.ListPeriodsAsync(ScopeTenantId, _actor.ActorId);
            foreach (var p in list) Periods.Add(new CampaignPeriodRowViewModel(p));
            StatusMessage = Periods.Count > 0
                ? $"{Periods.Count} kampaniya dövrü."
                : "Hələ kampaniya əlavə edilməyib.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kampaniyalar yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task AddAsync()
    {
        if (!CanManage) return;
        var name = (NewName ?? string.Empty).Trim();
        if (name.Length < CampaignPeriod.MinNameLength)
        {
            Warn($"Kampaniya adı ən azı {CampaignPeriod.MinNameLength} simvol olmalıdır.");
            return;
        }
        if (NewStartDate is null || NewEndDate is null)
        {
            Warn("Başlanğıc və bitmə tarixi mütləqdir."); return;
        }
        if (NewEndDate < NewStartDate)
        {
            Warn("Bitmə tarixi başlanğıcdan əvvəl ola bilməz."); return;
        }

        try
        {
            IsBusy = true;
            var start = DateOnly.FromDateTime(NewStartDate.Value);
            var end = DateOnly.FromDateTime(NewEndDate.Value);
            await _uc.CreatePeriodAsync(ScopeTenantId, _actor.ActorId, name, start, end);
            NewName = string.Empty;
            NewStartDate = DateTime.Today;
            NewEndDate = DateTime.Today.AddDays(30);
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Kampaniya əlavə", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task EndAsync(CampaignPeriodRowViewModel? row)
    {
        if (row is null || !CanManage) return;
        var ok = KompasDialog.Show(
            $"«{row.Name}» kampaniyası sona çatdırılsın (deaktiv)? Keçmiş statistika saxlanılır.",
            "Sona çatdır",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            await _uc.DeactivatePeriodAsync(ScopeTenantId, _actor.ActorId, row.Id);
            StatusMessage = $"«{row.Name}» sona çatdırıldı.";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Sona çatdırma", ex); }
        finally { IsBusy = false; }
    }

    private static void Warn(string msg) =>
        KompasDialog.Show(msg, "Yoxlama", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void HandleError(string action, Exception ex)
    {
        _log.LogWarning(ex, "Kampaniya: {Action} uğursuz", action);
        KompasDialog.Show(UserFacingError.Describe(ex), $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class CampaignPeriodRowViewModel
{
    public CampaignPeriodRowViewModel(CampaignPeriod p) { _p = p; }
    private readonly CampaignPeriod _p;

    public Guid Id => _p.Id;
    public string Name => _p.Name;
    public DateOnly StartDate => _p.StartDate;
    public DateOnly EndDate => _p.EndDate;
    public bool IsActive => _p.IsActive;
    public string StatusAz => _p.IsActive ? "Aktiv" : "Sona çatıb";

    public string DateRangeText =>
        $"{_p.StartDate:dd.MM.yyyy} → {_p.EndDate:dd.MM.yyyy}";

    public int DurationDays => _p.EndDate.DayNumber - _p.StartDate.DayNumber + 1;
}
