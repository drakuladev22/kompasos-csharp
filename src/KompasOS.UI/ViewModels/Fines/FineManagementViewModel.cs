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
/// <b>Filial sahəsi = aktorun <see cref="StoreScope"/>-u</b> (2026-09-26). Əvvəl burada
/// «müvəqqəti debug» <c>ScopeStoreId = Guid.Empty</c> vardı və heç vaxt doldurulmurdu:
/// icmal həmişə boş görünürdü, «Bütün Filiallara Göndər» heç nə nəşr etmirdi — kameranın
/// yazdığı cərimə işçiyə heç vaxt çatmırdı, etiraz mümkün deyildi (canlı QA).
/// </para>
/// </summary>
public partial class FineManagementViewModel : ObservableObject
{
    private readonly IFineRepository _repo;
    private readonly IEmployeeDirectory _employees;
    private readonly FineManagementUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FineManagementViewModel> _log;
    private readonly IStoreRepository? _stores;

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
        ILogger<FineManagementViewModel> log,
        IStoreRepository? stores = null)
    {
        _repo = repo; _employees = employees; _uc = uc; _actor = actor; _log = log; _stores = stores;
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
                StatusMessage = "Cərimələri nəşr etmək səlahiyyətiniz yoxdur.";
                return;
            }

            var employees = (await _employees.ListActiveAsync(_actor.CurrentScope)).ToDictionary(e => e.Id, e => e.FullName);
            var storeNames = await StoreNamesAsync();
            var pending = await _repo.ListPendingReviewInScopeAsync(_actor.CurrentStoreScope);
            foreach (var f in pending.OrderBy(f => f.IssuedAt))
            {
                // Ad tapılmasa GUID göstərilmir — deaktiv işçi/filial ola bilər.
                var name = employees.TryGetValue(f.EmployeeId, out var n) ? n : "İşçi #" + f.EmployeeId.ToString()[..8];
                var store = storeNames.TryGetValue(f.StoreId, out var s) ? s : "Filial #" + f.StoreId.ToString()[..8];
                _all.Add(new FineBatchRowViewModel(f, name, store));
            }
            ApplyFilter();

            // Boş halda boş sətir — boş vəziyyət kartı onsuz da görünür (təkrar mətn yox).
            StatusMessage = _all.Count > 0
                ? $"{_all.Count} cərimə nəşr gözləyir. «Bütün Filiallara Göndər» hamısını bir qərarla nəşr edir."
                : string.Empty;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Aylıq icmal yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex, "Aylıq icmal yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Filial adları — sətirdə filial göstərilir, çünki icmal artıq BÜTÜN filialları əhatə
    /// edir. Deaktiv filiallar da daxildir: cərimə bağlanmış filialın ola bilər.
    /// Oxunmasa icmal YENƏ göstərilir (qısa ID ilə) — ad xəritəsi bəzəkdir, qərar deyil.
    /// </summary>
    private async Task<Dictionary<Guid, string>> StoreNamesAsync()
    {
        if (_stores is null || _actor.CurrentScope.IsRoot) return new();
        try
        {
            var list = await _stores.ListAsync(_actor.CurrentScope, includeInactive: true);
            return list.ToDictionary(s => s.Id, s => s.Name);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "FINE_REVIEW_STORE_NAMES_FAILED");
            return new();
        }
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        var q = (SearchText ?? string.Empty).Trim();
        IEnumerable<FineBatchRowViewModel> src = _all;
        if (q.Length > 0)
            src = src.Where(r => r.EmployeeName.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || r.StoreName.Contains(q, StringComparison.OrdinalIgnoreCase));
        foreach (var r in src) Rows.Add(r);
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task PublishBatchAsync()
    {
        if (!CanPublish || _all.Count == 0) return;
        var ok = KompasDialog.Show(
            $"{_all.Count} cərimə nəşr edilsin? Hamısı bir qərarla nəşr olunur, işçilər onları görəcək və etiraz pəncərəsi açılacaq.",
            "Bütün Filiallara Göndər",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var result = await _uc.PublishAllInScopeAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId);
            await LoadAsync();
            // Nəticə YENİDƏN YÜKLƏMƏDƏN SONRA yazılır — əks halda LoadAsync onu sayla əvəz edərdi.
            StatusMessage = $"{result.AppliedFineIds.Count} cərimə nəşr olundu — işçilər artıq görür.";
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
            await LoadAsync();
            StatusMessage = $"{result.AppliedFineIds.Count} cərimə icmalda ləğv edildi — işçilərə görünməyəcək.";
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
            await LoadAsync();
            StatusMessage = result.AppliedFineIds.Count > 0
                ? $"Cərimə ləğv edildi: {row.EmployeeName}."
                : $"Cərimə tapılmadı (artıq nəşr və ya ləğv olunub).";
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
    public FineBatchRowViewModel(Fine fine, string employeeName, string storeName = "")
    {
        _f = fine; EmployeeName = employeeName; StoreName = storeName;
    }
    private readonly Fine _f;
    public Guid Id => _f.Id;
    public string EmployeeName { get; }
    public string StoreName { get; }
    public string AmountText => _f.Amount.ToString();
    public DateTimeOffset IssuedAt => _f.IssuedAt;
    public string SourceAz => _f.Source == FineSource.ManualCamera ? "Kamera (manual)" : "Avtomatik gecikmə";
    public bool HasPhoto => !string.IsNullOrEmpty(_f.PhotoEvidenceUrl);
}
