using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Documents;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.PosThresholds;

/// <summary>
/// SPEC Faza 4 — POS Səlahiyyət Siyasəti ekranı (Discount% + Void + Refund).
/// <see cref="PosThresholdUseCase"/>: CanManagePosThresholds + SELF-ESCALATION GUARD +
/// STRICT HIERARCHY GUARD (aktor öz-özünə və ya bərabər pilləyə hədd təyin edə bilməz).
/// </summary>
public partial class PosThresholdViewModel : ObservableObject
{
    public const int MinRevokeReasonLength = 10;

    private readonly PosThresholdUseCase _useCase;
    private readonly IEmployeeDirectory _directory;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PosThresholdViewModel> _log;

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

    public ObservableCollection<EmployeeChoice> Employees { get; } = new();

    /// <summary>Rol × Limit matrisi — skeleton. `IPosThresholdRepository.ListForTenantAsync`
    /// portu yaranana qədər in-memory işçi siyahısı üzərində scan edilir.</summary>
    public ObservableCollection<RoleMatrixRow> RoleMatrix { get; } = new();

    /// <summary>Y-18 — işçi siyahısı + rol matrisi yükləməsinin nəsil sayğacı.</summary>
    private readonly LoadGeneration _screenLoads = new();

    /// <summary>
    /// Y-18 — seçilmiş işçinin POS həddi. Köhnəlmiş nəticə burada birbaşa pul riskidir:
    /// ekranda A işçisinin adı, sahələrdə isə B-nin endirim faizi qalsa, «Yadda saxla»
    /// A-ya B-nin səlahiyyət həddini verir.
    /// </summary>
    private readonly LoadGeneration _thresholdLoads = new();

    [ObservableProperty] private EmployeeChoice? _selectedEmployee;
    [ObservableProperty] private PosPermissionThreshold? _current;
    [ObservableProperty] private decimal _maxDiscountPct;
    [ObservableProperty] private bool _canVoid;
    [ObservableProperty] private bool _canRefund;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _existingStatus = "Sətir yoxdur";
    [ObservableProperty] private bool _hasExistingActive;

    public PosThresholdViewModel(
        PosThresholdUseCase useCase,
        IEmployeeDirectory directory,
        ICurrentActorContext actor,
        ILogger<PosThresholdViewModel> log)
    {
        _useCase = useCase;
        _directory = directory;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        var load = _screenLoads.Begin();
        try
        {
            IsBusy = true;
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);

            if (load.IsStale) return;

            Employees.Clear();
            foreach (var e in list.OrderBy(e => e.FullName))
                Employees.Add(new EmployeeChoice(e.Id, e.FullName));
            await BuildRoleMatrixAsync(list, load);

            if (load.IsStale) return;
            StatusMessage = $"{Employees.Count} aktiv işçi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı alınmadı");
            if (!load.IsStale) StatusMessage = UserFacingError.Describe(ex);
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    /// <summary>
    /// Rol matrisi işçi-başına sorğu edir, ona görə uzun sürür. Y-18: hər sətri əlavə
    /// etməzdən əvvəl bileti yoxlayırıq — yeni yükləmə başlayıbsa yarımçıq matris cari
    /// (yeni) siyahının üstünə yazılmamalıdır.
    /// </summary>
    private async Task BuildRoleMatrixAsync(
        IReadOnlyList<KompasOS.Core.Interfaces.EmployeeSummary> employees,
        LoadGeneration.LoadToken load)
    {
        RoleMatrix.Clear();

        // BİR oxu (canlı QA 2026-10-03): əvvəl hər işçi üçün ayrıca icazə + hədd sorğusu idi — uzaq
        // pooler-lə ekran 15 s-də yüklənmirdi. Aktorun öz sətri oxunmur (self-escalation guard UC-də).
        IReadOnlyDictionary<Guid, KompasOS.Core.Domain.PosThresholds.PosPermissionThreshold> byEmployee;
        try
        {
            byEmployee = await _useCase.GetThresholdsAsync(
                ScopeTenantId, _actor.ActorId, employees.Where(e => e.Id != _actor.ActorId).Select(e => e.Id).ToList());
        }
        catch (UnauthorizedAccessException)
        {
            // Aktorun POS hədlərini idarə icazəsi yoxdur — matris hədsiz (0) görünür.
            byEmployee = new Dictionary<Guid, KompasOS.Core.Domain.PosThresholds.PosPermissionThreshold>();
        }
        if (load.IsStale) return;

        // Rol üzrə qruplaşdır → hər rol üçün mövcud POS həddləri yığ.
        foreach (var g in employees.GroupBy(e => e.Role).OrderBy(g => (int)g.Key))
        {
            var thresholds = g.Where(e => byEmployee.ContainsKey(e.Id)).Select(e => byEmployee[e.Id]).ToList();
            var avg = thresholds.Count > 0 ? thresholds.Average(t => t.MaxDiscountPct) : 0m;
            RoleMatrix.Add(new RoleMatrixRow(
                Role: g.Key,
                RoleName: g.Key.ToString(),
                EmployeeIds: g.Select(e => e.Id).ToArray(),
                EmployeeCount: g.Count(),
                AvgDiscount: avg,
                NewDiscount: avg,
                NewCanVoid: thresholds.Any(t => t.CanVoid),
                NewCanRefund: thresholds.Any(t => t.CanRefund)));
        }
    }

    [RelayCommand]
    private async Task ApplyMatrixRoleAsync(RoleMatrixRow? row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            int ok = 0, skipped = 0, failed = 0;
            foreach (var id in row.EmployeeIds)
            {
                try
                {
                    if (id == _actor.ActorId) { skipped++; continue; }
                    await _useCase.SetThresholdAsync(
                        _actor.CurrentStoreScope, Guid.NewGuid(),
                        ScopeTenantId, _actor.ActorId, id,
                        row.NewDiscount, row.NewCanVoid, row.NewCanRefund,
                        note: $"Rol matrisi: {row.RoleName}");
                    ok++;
                }
                catch (UnauthorizedAccessException) { skipped++; }
                catch (Exception ex)
                {
                    failed++;
                    _log.LogWarning(ex, "Rol matrisi tətbiqi uğursuz oldu {Id}", id);
                }
            }
            StatusMessage = $"{row.RoleName}: OK {ok}, hiyerarxiya/self skipped {skipped}, uğursuz {failed}.";
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedEmployeeChanged(EmployeeChoice? value) => _ = LoadThresholdAsync();

    private async Task LoadThresholdAsync()
    {
        var load = _thresholdLoads.Begin();

        Current = null;
        HasExistingActive = false;
        var employee = SelectedEmployee;
        if (employee is null) return;

        try
        {
            IsBusy = true;
            var threshold = await _useCase.GetThresholdAsync(ScopeTenantId, _actor.ActorId, employee.Id);

            // Y-18: gözləmə müddətində başqa işçi seçilibsə bu hədd BAŞQA adamındır —
            // yazsaydıq, «Yadda saxla» cari işçiyə yad səlahiyyət həddi tətbiq edərdi.
            if (load.IsStale) return;

            Current = threshold;
            if (Current is null)
            {
                MaxDiscountPct = 0m;
                CanVoid = false;
                CanRefund = false;
                Note = null;
                ExistingStatus = "Sətir yoxdur — yeni yaradılacaq.";
            }
            else
            {
                MaxDiscountPct = Current.MaxDiscountPct;
                CanVoid = Current.CanVoid;
                CanRefund = Current.CanRefund;
                Note = Current.Note;
                HasExistingActive = Current.IsActive;
                ExistingStatus = Current.IsActive
                    ? $"Aktiv, son yeniləmə {Current.UpdatedAt:dd.MM.yyyy HH:mm} UTC"
                    : $"GERİ ALINIB {Current.DeactivatedAt:dd.MM.yyyy HH:mm} UTC";
            }
            StatusMessage = null;
        }
        catch (UnauthorizedAccessException uex) { if (!load.IsStale) StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "POS həddi alınmadı");
            if (!load.IsStale) StatusMessage = UserFacingError.Describe(ex);
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (SelectedEmployee is null) return;
        if (MaxDiscountPct < 0m || MaxDiscountPct > PosPermissionThreshold.MaxDiscountHardCeiling)
        {
            KompasDialog.Show(
                $"Endirim faizi 0–{PosPermissionThreshold.MaxDiscountHardCeiling} arasında olmalıdır.",
                "Yanlış dəyər", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var updated = await _useCase.SetThresholdAsync(
                _actor.CurrentStoreScope, Guid.NewGuid(),
                ScopeTenantId, _actor.ActorId, SelectedEmployee.Id,
                MaxDiscountPct, CanVoid, CanRefund, Note);
            Current = updated;
            HasExistingActive = updated.IsActive;
            ExistingStatus = $"Yenilədi — {updated.UpdatedAt:dd.MM.yyyy HH:mm} UTC";
            StatusMessage = $"«{SelectedEmployee.FullName}» üçün POS həddi yeniləndi.";
        }
        catch (UnauthorizedAccessException uex)
        {
            StatusMessage = uex.Message;
            KompasDialog.Show(uex.Message, "Səlahiyyət", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException iex)
        {
            StatusMessage = iex.Message;
            KompasDialog.Show(iex.Message, "Qayda pozuntusu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "POS həddi yazılmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RevokeAsync()
    {
        if (SelectedEmployee is null || Current is null || !Current.IsActive) return;

        var reason = ReasonInputWindow.Prompt(
            "POS səlahiyyətini geri al",
            $"«{SelectedEmployee.FullName}» üçün POS səlahiyyəti soft-delete edilir. Səbəb " +
            $"(minimum {MinRevokeReasonLength} simvol):",
            MinRevokeReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var updated = await _useCase.RevokeThresholdAsync(
                _actor.CurrentStoreScope, Guid.NewGuid(),
                ScopeTenantId, _actor.ActorId, SelectedEmployee.Id);
            Current = updated;
            HasExistingActive = false;
            ExistingStatus = $"GERİ ALINDI ({reason.Length} simvol səbəb yazıldı)";
            StatusMessage = $"«{SelectedEmployee.FullName}» üçün POS səlahiyyəti geri alındı.";
        }
        catch (UnauthorizedAccessException uex)
        {
            StatusMessage = uex.Message;
            KompasDialog.Show(uex.Message, "Səlahiyyət", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "POS həddi geri alınmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Rol × Limit matrisi sətri (skeleton). TODO(port):
/// <c>IPosThresholdRepository.ListForTenantAsync(tenantId, ct)</c> + rol-səviyyəli defolt anlayışı
/// əlavə olunanda bu tip da genişlənəcək (`RoleDefault` vs `PerEmployeeOverride` fərqi).</summary>
public sealed class RoleMatrixRow : System.ComponentModel.INotifyPropertyChanged
{
    private decimal _newDiscount;
    private bool _newCanVoid;
    private bool _newCanRefund;

    public RoleMatrixRow(
        KompasOS.Core.Domain.Auth.SystemRole Role,
        string RoleName,
        Guid[] EmployeeIds,
        int EmployeeCount,
        decimal AvgDiscount,
        decimal NewDiscount,
        bool NewCanVoid,
        bool NewCanRefund)
    {
        this.Role = Role;
        this.RoleName = RoleName;
        this.EmployeeIds = EmployeeIds;
        this.EmployeeCount = EmployeeCount;
        this.AvgDiscount = AvgDiscount;
        _newDiscount = NewDiscount;
        _newCanVoid = NewCanVoid;
        _newCanRefund = NewCanRefund;
    }

    public KompasOS.Core.Domain.Auth.SystemRole Role { get; }
    public string RoleName { get; }
    public Guid[] EmployeeIds { get; }
    public int EmployeeCount { get; }
    public decimal AvgDiscount { get; }

    public decimal NewDiscount { get => _newDiscount; set { _newDiscount = value; Notify(nameof(NewDiscount)); } }
    public bool NewCanVoid { get => _newCanVoid; set { _newCanVoid = value; Notify(nameof(NewCanVoid)); } }
    public bool NewCanRefund { get => _newCanRefund; set { _newCanRefund = value; Notify(nameof(NewCanRefund)); } }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
