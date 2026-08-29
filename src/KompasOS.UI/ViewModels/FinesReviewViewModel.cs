using System;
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

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Gözləyən cərimə icmalı (PENDING_REVIEW) — yalnız <c>can_publish_fines</c> icazəsi olan
/// (Root/CEO/Admin/HR Admin) görür; kamera-tipli rol HEÇ VAXT bu flag-i daşımır (hardlock,
/// bax <see cref="PermissionCatalog.IsCameraOnly"/>) — sidebar-da bu ekran onlara görünmür.
/// Təsdiq/rədd <see cref="FineReviewUseCase"/>-ə həvalə olunur (icazə+audit domen tərəfindədir).
/// <para>
/// <b>SPEC:</b> real <c>ICurrentActorContext.TenantId</c>/<c>StoreId</c> gələnədək
/// <see cref="ScopeTenantId"/>/<see cref="ScopeStoreId"/> MÜVƏQQƏTİ DEBUG SCOPE-dur — bu qərar
/// team-lead tərəfindən verilib (Store aqreqatı/<c>IStoreDirectory</c> + real login-dən doldurma
/// arch-b2 planının Batch #4-ündə, ayrıca cross-cutting dalğa kimi gələcək).
/// </para>
/// <para>
/// "Etiraz" düyməsi BURADA YOXDUR: etiraz yalnız NƏŞR OLUNMUŞ (Published) cəriməyə aiddir
/// (<see cref="AppealStatus"/>) — bu ekrandakı bütün sətirlər hələ PENDING_REVIEW-dur, deməli
/// heç birinin etiraz pəncərəsi açılmayıb.
/// </para>
/// </summary>
public partial class FinesReviewViewModel : ObservableObject
{
    private readonly IFineRepository _fines;
    private readonly IEmployeeDirectory _employees;
    private readonly FineReviewUseCase _review;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FinesReviewViewModel> _log;

    public ObservableCollection<FineRowViewModel> PendingFines { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope (bax sinif başlığı).</summary>
    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope (bax sinif başlığı).</summary>
    public Guid ScopeStoreId { get; set; } = Guid.Empty;

    public FinesReviewViewModel(
        IFineRepository fines,
        IEmployeeDirectory employees,
        FineReviewUseCase review,
        ICurrentActorContext actor,
        ILogger<FinesReviewViewModel> log)
    {
        _fines = fines;
        _employees = employees;
        _review = review;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Gözləyən cərimələr yüklənir…";

            var employeesById = (await _employees.ListActiveAsync(_actor.CurrentScope))
                .ToDictionary(e => e.Id, e => e.FullName);

            var list = await _fines.ListPendingReviewAsync(_actor.CurrentScope, ScopeStoreId);
            PendingFines.Clear();
            foreach (var f in list.OrderBy(f => f.IssuedAt))
            {
                var name = employeesById.TryGetValue(f.EmployeeId, out var n) ? n : f.EmployeeId.ToString();
                PendingFines.Add(new FineRowViewModel(f, name));
            }

            StatusMessage = list.Count > 0
                ? $"{list.Count} cərimə icmal gözləyir."
                : "Gözləyən cərimə yoxdur (mağaza kataloqu hələ qoşulmayıbsa scope boş qala bilər).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Gözləyən cərimə siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>Düymə-səviyyəli əlavə mühafizə (defence-in-depth): sidebar naviqasiyası artıq
    /// can_publish_fines olmayanı bu ekrana buraxmır, amma əməliyyat düymələri özləri də
    /// eyni yoxlamanı təkrarlayır — SEC-001 kamera-tipli rolun heç vaxt bu flag-i
    /// daşımadığı üçün burada da bağlı qalır.</summary>
    private bool CanReview() => PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(Permission.CanPublishFines);

    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task Approve(FineRowViewModel row)
    {
        var confirm = MessageBox.Show(
            $"«{row.EmployeeName}» üçün {row.Amount} cərimə bütün filiallara göndərilsin (nəşr edilsin)?",
            "Cəriməni təsdiqlə",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            await _review.ApproveAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, row.Fine.Id);
            StatusMessage = $"Cərimə nəşr olundu: {row.EmployeeName}.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cərimə təsdiqi uğursuz oldu");
            MessageBox.Show(ex.Message, "Təsdiq uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task Reject(FineRowViewModel row)
    {
        var reason = ReasonInputWindow.Prompt(
            "Cəriməni rədd et",
            $"«{row.EmployeeName}» üçün cərimənin icmalda ləğvi (heç vaxt nəşr olunmayacaq) səbəbi " +
            $"(minimum {Fine.MinReversalReasonLength} simvol):",
            Fine.MinReversalReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            await _review.RejectAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, row.Fine.Id, reason);
            StatusMessage = $"Cərimə rədd edildi: {row.EmployeeName}.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cərimə rəddi uğursuz oldu");
            MessageBox.Show(ex.Message, "Rədd uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Bir gözləyən cərimə sətrinin göstərim modeli.</summary>
public sealed class FineRowViewModel
{
    public FineRowViewModel(Fine fine, string employeeName)
    {
        Fine = fine;
        EmployeeName = employeeName;
    }

    public Fine Fine { get; }
    public string EmployeeName { get; }

    /// <summary>Cərimə növü kataloqu (FineTypeId → ad) Core-da hələ yoxdur — mənbə göstərilir.</summary>
    public string SourceDescription => Fine.Source == FineSource.ManualCamera
        ? "Kamera (manual)"
        : "Avtomatik gecikmə";

    public string Amount => Fine.Amount.ToString();
    public DateTimeOffset IssuedAt => Fine.IssuedAt;
    public string Status => Fine.Status switch
    {
        FineStatus.PendingReview => "İcmal gözləyir",
        FineStatus.Published => "Nəşr olunub",
        FineStatus.Reversed => "Ləğv edilib",
        FineStatus.Reduced => "Azaldılıb",
        _ => Fine.Status.ToString(),
    };
}
