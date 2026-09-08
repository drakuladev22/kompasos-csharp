using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.SalesReview;

/// <summary>
/// SPEC bölmə 6, Faza 6.2 — Şübhəli/Təyin olunmamış satış növbəsi (Sales Review Queue).
/// <para>
/// <b>Qapı — <see cref="Permission.CanManageSalesPoints"/>:</b> ayrı flag yaradılmadı,
/// çünki «xalları düzəltmək = satışı yenidən təyin etmək» eyni məsuliyyət kateqoriyasıdır.
/// Store Manager-ə DEFOLT verilmir — anti-fraud struktur zəmanəti (bax use case başlığı).
/// </para>
/// <para>
/// <b>«Bu satıcıya təyin et»:</b> hədəf işçini <see cref="Employees"/> siyahısından seçib
/// səbəb yazmaq (min <see cref="SalesReviewQueueUseCase.MinReasonLength"/> simvol). Reject
/// deyil — satışın hansısa satıcıya bağlanması vacibdir. «Təsdiqlə» sistemin təxmininə
/// razılaşır (xal toxunulmur).
/// </para>
/// </summary>
public partial class SalesReviewQueueViewModel : ObservableObject
{
    private readonly SalesReviewQueueUseCase _uc;
    private readonly IEmployeeDirectory _employees;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<SalesReviewQueueViewModel> _log;

    public ObservableCollection<SalesReviewRowViewModel> Queue { get; } = new();
    public ObservableCollection<EmployeeSummary> Employees { get; } = new();

    [ObservableProperty] private bool _isBusy;

    /// <summary>
    /// Sonuncu yükləmə UĞURSUZ oldu? Boş-vəziyyət kartı buna baxır.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> yükləmə sınanda ekran yenə də «… yoxdur» kartını göstərirdi və
    /// BİLİNMƏYƏN vəziyyəti təsdiqlənmiş fakt kimi təqdim edirdi. İstifadəçi «hər şey
    /// qaydasındadır» qənaətinə gəlib yoxlamanı dayandırırdı — halbuki data sadəcə gəlməmişdi.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private SalesReviewRowViewModel? _selectedRow;
    [ObservableProperty] private EmployeeSummary? _selectedEmployee;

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

    public bool CanReview =>
        _actor.HasPermission(Permission.CanManageSalesPoints);

    public SalesReviewQueueViewModel(
        SalesReviewQueueUseCase uc,
        IEmployeeDirectory employees,
        ICurrentActorContext actor,
        ILogger<SalesReviewQueueViewModel> log)
    {
        _uc = uc; _employees = employees; _actor = actor; _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            // Hər yükləmə cəhdi bayrağı SIFIRLAYIR: əks halda bir uğursuzluqdan sonra ekran
            // həmişəlik «yüklənmədi» vəziyyətində qalardı və uğurlu təkrar cəhd görünməzdi.
            LoadFailed = false;
            StatusMessage = "Növbə yüklənir…";

            Employees.Clear();
            foreach (var e in await _employees.ListActiveAsync(_actor.CurrentScope)) Employees.Add(e);

            Queue.Clear();
            if (CanReview)
            {
                var items = await _uc.QueueAsync(ScopeTenantId, _actor.ActorId);
                foreach (var it in items.OrderBy(i => i.TransactionDate)) Queue.Add(new SalesReviewRowViewModel(it));
                StatusMessage = Queue.Count > 0
                    ? $"{Queue.Count} sətir manual həll gözləyir."
                    : "Növbə boşdur — bütün satışlar bağlanıb.";
            }
            else
            {
                StatusMessage = "«can_manage_sales_points» səlahiyyəti yoxdur.";
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Sales review queue yüklənmədi");
            LoadFailed = true;
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task ReassignAsync(SalesReviewRowViewModel? row)
    {
        var target = row ?? SelectedRow;
        if (target is null || !CanReview) return;
        if (SelectedEmployee is null)
        {
            KompasDialog.Show("Əvvəlcə hədəf satıcını sağdakı siyahıdan seçin.",
                "Satıcı seçilməyib", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var reason = ReasonInputWindow.Prompt(
            "Satışı satıcıya təyin et",
            $"«{target.OneCDocumentId}» ({target.GrossAmountText}) satışı " +
            $"«{SelectedEmployee.FullName}» adına yazılacaq. Səbəb " +
            $"(min. {SalesReviewQueueUseCase.MinReasonLength} simvol):",
            SalesReviewQueueUseCase.MinReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            await _uc.ReassignAsync(
                _actor.CurrentStoreScope, target.StoreId ?? Guid.NewGuid(),
                ScopeTenantId, _actor.ActorId, target.TransactionId,
                SelectedEmployee.Id, SelectedEmployee.FullName, reason);
            StatusMessage = $"«{target.OneCDocumentId}» → {SelectedEmployee.FullName}.";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Təyinat", ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ConfirmAsync(SalesReviewRowViewModel? row)
    {
        var target = row ?? SelectedRow;
        if (target is null || !CanReview) return;
        if (target.IsUnassigned)
        {
            KompasDialog.Show("Təyin olunmamış sətir təsdiqlənə bilməz — əvvəlcə satıcı təyin edin.",
                "Yoxlama", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var ok = KompasDialog.Show(
            $"«{target.SuggestedEmployeeName}» kimi sistem təxmini təsdiqlənsin?",
            "Təsdiqləyin", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            await _uc.ConfirmAsync(
                _actor.CurrentStoreScope, target.StoreId ?? Guid.NewGuid(),
                ScopeTenantId, _actor.ActorId, target.TransactionId);
            StatusMessage = $"«{target.OneCDocumentId}» sistem təxmini ilə bağlandı.";
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Təsdiq", ex); }
        finally { IsBusy = false; }
    }

    private void HandleError(string action, Exception ex)
    {
        _log.LogWarning(ex, "Sales review queue: {Action} uğursuz", action);
        KompasDialog.Show(UserFacingError.Describe(ex), $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class SalesReviewRowViewModel
{
    public SalesReviewRowViewModel(SalesReviewItem item) { _item = item; }
    private readonly SalesReviewItem _item;

    public Guid TransactionId => _item.TransactionId;
    public string OneCDocumentId => _item.OneCDocumentId;
    public string OneCStoreCode => _item.OneCStoreCode;
    public string ServerName => _item.ServerName;
    public string GrossAmountText => _item.GrossAmount.ToString();
    public DateTimeOffset TransactionDate => _item.TransactionDate;
    public bool IsUnassigned => _item.IsUnassigned;
    public Guid? StoreId => _item.StoreId;
    public string BadgeAz => _item.BadgeAz;
    public string SuggestedEmployeeName => _item.SuggestedEmployeeName;
    public string? MatchReason => _item.MatchReason;

    /// <summary>Səviyyəni «Təyin olunmayıb» olanlarda qırmızı, «Şübhəli» olanlarda amber göstərmək üçün.</summary>
    public string SeverityKey => _item.IsUnassigned ? "State.Danger" : "State.Warning";
}
