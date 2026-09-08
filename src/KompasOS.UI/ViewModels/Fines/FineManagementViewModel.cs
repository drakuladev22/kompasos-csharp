using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Fines;

/// <summary>
/// SPEC bölmə 4/6 — Aylıq İcmal (batch review). <see cref="ViewModels.FinesReviewViewModel"/>
/// tək cərimə üçündür — bu ekran isə TOPLU əməliyyatlar üçündür:
/// (a) «Bütün Filiallara Göndər» → seçilmiş mağazanın bütün gözləyən cərimələri EYNI
/// <c>batch_id</c> ilə nəşr olunur (SEC-8 audit tapıntısı — bir icmalın hansı toplu qərarda
/// bağlandığı sonradan sorula bilməlidir);
/// (b) «Sil» → seçilmiş cərimələr icmalda ləğv olunur (heç vaxt işçiyə görünmür).
/// <para>
/// <b>Qapı — <see cref="Permission.CanPublishFines"/>:</b> kamera-tipli rol bu flag-i HEÇ VAXT
/// daşıya bilmir (bax <see cref="PermissionCatalog"/> <c>IsCameraOnly</c>); Store Manager-ə də
/// defolt verilmir.
/// </para>
/// <para>
/// <b>SPEC:</b> Store aqreqatı hələ UI-a bağlanmayıb — <see cref="ScopeStoreId"/> müvəqqəti
/// debug scope-dur (bax <see cref="ViewModels.FinesReviewViewModel"/> ilə eyni naxış).
/// </para>
/// </summary>
public partial class FineManagementViewModel : ObservableObject
{
    private readonly IFineRepository _repo;
    private readonly IEmployeeDirectory _employees;
    private readonly FineManagementUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FineManagementViewModel> _log;

    public ObservableCollection<FineBatchRowViewModel> Rows { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _searchText = string.Empty;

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
    public Guid ScopeStoreId { get; set; } = Guid.Empty;

    /// <summary>
    /// Senior review #5 fix: əvvəl <c>PermissionCatalog.DefaultsByRole[...]</c> ilə yalnız
    /// ROL-DEFOLTU yoxlanılırdı, fərdi override-lar görünmürdü — domen isə override-a
    /// üstünlük verir (<c>Employee.HasPermission</c>). Səlahiyyəti geri alınmış HrAdmin
    /// düyməni aktiv görür, klikləyəndə isə izahsız <c>UnauthorizedAccessException</c>
    /// alırdı. <see cref="ICurrentActorContext.HasPermission"/> grant/revoke-u nəzərə alır.
    /// </summary>
    public bool CanPublish => _actor.HasPermission(Permission.CanPublishFines);

    public FineManagementViewModel(
        IFineRepository repo,
        IEmployeeDirectory employees,
        FineManagementUseCase uc,
        ICurrentActorContext actor,
        ILogger<FineManagementViewModel> log)
    {
        _repo = repo; _employees = employees; _uc = uc; _actor = actor; _log = log;
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private List<FineBatchRowViewModel> _all = new();

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Aylıq icmal yüklənir…";
            Rows.Clear(); _all.Clear();

            if (!CanPublish)
            {
                StatusMessage = "«can_publish_fines» səlahiyyəti yoxdur.";
                return;
            }

            var employees = (await _employees.ListActiveAsync(_actor.CurrentScope)).ToDictionary(e => e.Id, e => e.FullName);
            var pending = await _repo.ListPendingReviewAsync(_actor.CurrentScope, ScopeStoreId);
            foreach (var f in pending.OrderBy(f => f.IssuedAt))
            {
                var name = employees.TryGetValue(f.EmployeeId, out var n) ? n : f.EmployeeId.ToString();
                _all.Add(new FineBatchRowViewModel(f, name));
            }
            ApplyFilter();

            StatusMessage = _all.Count > 0
                ? $"{_all.Count} cərimə gözləyir. «Bütün Filiallara Göndər» hamısını EYNI batch-lə nəşr edir."
                : "Gözləyən cərimə yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Aylıq icmal yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        var q = (SearchText ?? string.Empty).Trim();
        IEnumerable<FineBatchRowViewModel> src = _all;
        if (q.Length > 0)
            src = src.Where(r => r.EmployeeName.Contains(q, StringComparison.OrdinalIgnoreCase));
        foreach (var r in src) Rows.Add(r);
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task PublishBatchAsync()
    {
        if (!CanPublish || _all.Count == 0) return;
        var ok = KompasDialog.Show(
            $"{_all.Count} cərimə bütün filiallara göndərilsin? Bu, hamısını EYNI batch-lə nəşr edir və işçilərə görünəcək.",
            "Bütün Filiallara Göndər",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var result = await _uc.PublishBatchAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, ScopeStoreId);
            StatusMessage = $"Batch nəşr olundu: {result.AppliedFineIds.Count} cərimə (batch_id={result.BatchId}).";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Batch nəşr", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DiscardBatchAsync()
    {
        if (!CanPublish || _all.Count == 0) return;
        var reason = ReasonInputWindow.Prompt(
            "Bütün icmalı sil",
            $"{_all.Count} cərimənin HAMISI icmalda ləğv edilsin? Heç vaxt işçiyə görünməyəcək. " +
            $"Səbəb (min. {Fine.MinReversalReasonLength} simvol) audit-də qalır:",
            Fine.MinReversalReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var ids = _all.Select(r => r.Id).ToList();
            var result = await _uc.DiscardBatchAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, ids, reason);
            StatusMessage = $"Batch ləğv edildi: {result.AppliedFineIds.Count} cərimə (batch_id={result.BatchId}).";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Batch ləğv", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DiscardSingleAsync(FineBatchRowViewModel? row)
    {
        if (row is null || !CanPublish) return;
        var reason = ReasonInputWindow.Prompt(
            "Cəriməni sil",
            $"«{row.EmployeeName}» üçün {row.AmountText} cərimə icmalda ləğv edilsin? " +
            $"Səbəb (min. {Fine.MinReversalReasonLength} simvol):",
            Fine.MinReversalReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var result = await _uc.DiscardBatchAsync(
                _actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, new[] { row.Id }, reason);
            StatusMessage = result.AppliedFineIds.Count > 0
                ? $"Cərimə ləğv edildi: {row.EmployeeName}."
                : $"Cərimə tapılmadı (artıq nəşr və ya ləğv olunub).";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Tək cərimə ləğv", ex); }
        finally { IsBusy = false; }
    }

    private void HandleError(string action, Exception ex)
    {
        _log.LogWarning(ex, "Fine management: {Action} uğursuz", action);
        KompasDialog.Show(UserFacingError.Describe(ex), $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class FineBatchRowViewModel
{
    public FineBatchRowViewModel(Fine fine, string employeeName)
    {
        _f = fine; EmployeeName = employeeName;
    }
    private readonly Fine _f;
    public Guid Id => _f.Id;
    public string EmployeeName { get; }
    public string AmountText => _f.Amount.ToString();
    public DateTimeOffset IssuedAt => _f.IssuedAt;
    public string SourceAz => _f.Source == FineSource.ManualCamera ? "Kamera (manual)" : "Avtomatik gecikmə";
    public bool HasPhoto => !string.IsNullOrEmpty(_f.PhotoEvidenceUrl);
}
