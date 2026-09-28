using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Rewards;

/// <summary>
/// «Aylıq Satış Xalları» — 1C satışından hesablanan xalın təsdiqi.
///
/// <para>
/// <b>Qapı — <see cref="Permission.CanApproveSalesPoints"/></b> (sahib 2026-09-28: «Root təyin
/// edə bilsin kim bu satışları və balları təsdiq edəcək»). Dərəcə (neçə AZN = 1 xal) Root
/// parametridir və ekranda HƏR DƏFƏ göstərilir — təsdiqləyən hansı qayda ilə yazdığını görür.
/// </para>
///
/// <para>
/// <b>Ekranın rəqəmi yalnız önizləmədir:</b> «Təsdiqlə» seçilmiş işçilərin kimliyini göndərir,
/// xal isə use-case-də YENİDƏN hesablanır (<see cref="MonthlySalesPointsUseCase.ApproveAsync"/>).
/// Önizləmədən sonra gələn 1C sənədi və ya başqa təsdiqləyənin yazısı belə nəzərə alınır.
/// </para>
/// </summary>
public partial class MonthlySalesPointsViewModel : ObservableObject
{
    /// <summary>Seçilə bilən aylar — cari ay daxil geriyə bu qədər. Ekran siyahısının ölçüsüdür.</summary>
    private const int MonthsBack = 12;

    private readonly MonthlySalesPointsUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<MonthlySalesPointsViewModel> _log;

    public ObservableCollection<MonthOption> Months { get; } = new();
    public ObservableCollection<MonthlySalesRowViewModel> Rows { get; } = new();

    [ObservableProperty] private MonthOption? _selectedMonth;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _rateText = string.Empty;
    [ObservableProperty] private string? _reviewQueueText;
    [ObservableProperty] private string? _currentMonthText;
    [ObservableProperty] private string _selectionSummary = string.Empty;

    public bool CanApprove => _actor.HasPermission(Permission.CanApproveSalesPoints);

    /// <summary>Testdə əvəz olunur — defolt KompasDialog.</summary>
    public Func<string, string, bool> Confirm { get; set; } =
        (title, message) => KompasDialog.Show(message, title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool _suppressMonthReload;

    public MonthlySalesPointsViewModel(
        MonthlySalesPointsUseCase uc, ICurrentActorContext actor, ILogger<MonthlySalesPointsViewModel> log)
    {
        _uc = uc ?? throw new ArgumentNullException(nameof(uc));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        FillMonths(DateOnly.FromDateTime(DateTime.Today));
    }

    /// <summary>
    /// Ay siyahısı. Defolt — ƏVVƏLKİ ay: xal adətən bağlanmış ay üçün təsdiqlənir, cari ay
    /// yarımçıqdır. Siyahı ekran üçündür; gələcək ay qadağası use-case-dədir.
    /// </summary>
    internal void FillMonths(DateOnly today)
    {
        _suppressMonthReload = true;
        Months.Clear();
        var current = MonthlySalesPoints.MonthStart(today);
        for (var i = 0; i < MonthsBack; i++)
        {
            var m = current.AddMonths(-i);
            Months.Add(new MonthOption(m, i == 0 ? $"{MonthlySalesPoints.MonthLabel(m)} (cari)" : MonthlySalesPoints.MonthLabel(m)));
        }
        SelectedMonth = Months.Count > 1 ? Months[1] : Months.FirstOrDefault();
        _suppressMonthReload = false;
    }

    partial void OnSelectedMonthChanged(MonthOption? value)
    {
        if (_suppressMonthReload || value is null) return;
        _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            DetachRows();
            Rows.Clear();
            ReviewQueueText = null;
            CurrentMonthText = null;
            if (!CanApprove)
            {
                StatusMessage = "Aylıq satış xallarını təsdiqləmək səlahiyyətiniz yoxdur.";
                return;
            }
            if (SelectedMonth is not { } month) return;

            var preview = await _uc.PreviewAsync(_actor.ActingScope.TenantId, _actor.ActorId,
                _actor.CurrentStoreScope, month.Start).ConfigureAwait(true);
            Apply(preview);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SALES_POINTS_MONTH_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Aylıq satış yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Saf proyeksiya — testlər WPF-siz çağırır.</summary>
    internal void Apply(MonthlySalesPreview preview)
    {
        DetachRows();
        Rows.Clear();
        foreach (var r in preview.Rows)
        {
            var row = new MonthlySalesRowViewModel(r);
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }

        RateText = preview.Rate > 0m
            ? string.Create(CultureInfo.InvariantCulture, $"Dərəcə: {preview.Rate:0.##} AZN satış = 1 xal (Root parametri)")
            : "Dərəcə düzgün deyil — Root panelində «Satış xalları» bölməsini yoxlayın.";
        ReviewQueueText = preview.ReviewQueueCount > 0
            ? string.Create(CultureInfo.InvariantCulture,
                $"{preview.ReviewQueueCount} sənəd ({preview.ReviewQueueTotal:0.00} AZN) «Şübhəli satışlar» növbəsindədir — işçiyə bağlanana qədər heç kimə xal vermir.")
            : null;
        CurrentMonthText = preview.IsCurrentMonth
            ? "Bu ay hələ bitməyib — indi təsdiqlənən xal qismən olacaq, qalanı ay sonunda əlavə təsdiqlə yazılır."
            : null;

        var pending = Rows.Count(r => r.CanSelect);
        StatusMessage = Rows.Count == 0
            ? "Bu ay üçün işçiyə bağlanmış satış yoxdur."
            : pending == 0
                ? "Bu ayın bütün xalları artıq yazılıb."
                : $"{pending} işçiyə xal yazıla bilər.";
        UpdateSelectionSummary();
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private void SelectAll()
    {
        var target = Rows.Any(r => r.CanSelect && !r.IsSelected);
        foreach (var r in Rows.Where(r => r.CanSelect)) r.IsSelected = target;
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (!CanApprove || IsBusy || SelectedMonth is not { } month) return;
        var chosen = Rows.Where(r => r.IsSelected && r.CanSelect).ToList();
        if (chosen.Count == 0)
        {
            StatusMessage = "Təsdiqləmək üçün ən azı bir işçi seçin.";
            return;
        }

        var total = chosen.Sum(r => r.ToAward);
        if (!Confirm("Satış xallarını təsdiqlə",
                $"{month.Label}: {chosen.Count} işçiyə cəmi {total} xal yazılsın?\n\n"
                + "Xal işçinin balansına düşür və hədiyyəyə dəyişilə bilər. Rəqəm yazı anında yenidən hesablanır."))
            return;

        string message;
        try
        {
            IsBusy = true;
            var result = await _uc.ApproveAsync(_actor.ActingScope.TenantId, _actor.ActorId, _actor.CurrentStoreScope,
                month.Start, chosen.Select(r => r.EmployeeId).ToList()).ConfigureAwait(true);
            message = Describe(result);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SALES_POINTS_APPROVE_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Xallar yazılmadı");
            return;
        }
        finally { IsBusy = false; }

        await LoadAsync().ConfigureAwait(true);
        StatusMessage = message;
    }

    internal static string Describe(MonthlyApprovalResult r)
    {
        var parts = new List<string> { $"{r.EmployeesAwarded} işçiyə cəmi {r.PointsAwarded} xal yazıldı." };
        if (r.NotWritten > 0) parts.Add($"{r.NotWritten} işçi yazılmadı — başqası eyni anda təsdiqləyib və ya siyahı dəyişib; yeniləyib yoxlayın.");
        if (r.NothingToAward > 0) parts.Add($"{r.NothingToAward} işçinin yazılacaq xalı qalmayıb.");
        if (r.SelfBlocked > 0) parts.Add("Öz xalınızı təsdiqləyə bilməzsiniz — onu başqa təsdiqləyən yazmalıdır.");
        return string.Join(" ", parts);
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MonthlySalesRowViewModel.IsSelected)) UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var chosen = Rows.Where(r => r.IsSelected && r.CanSelect).ToList();
        SelectionSummary = chosen.Count == 0 ? string.Empty : $"Seçilib: {chosen.Count} işçi · {chosen.Sum(r => r.ToAward)} xal";
    }

    private void DetachRows()
    {
        foreach (var r in Rows) r.PropertyChanged -= OnRowChanged;
    }
}

public sealed record MonthOption(DateOnly Start, string Label);

public sealed partial class MonthlySalesRowViewModel : ObservableObject
{
    private readonly MonthlySalesPreviewRow _row;

    public MonthlySalesRowViewModel(MonthlySalesPreviewRow row) => _row = row;

    public Guid EmployeeId => _row.Source.EmployeeId;
    public string EmployeeName => string.IsNullOrWhiteSpace(_row.Source.EmployeeName) ? "—" : _row.Source.EmployeeName;
    public string StoreName => _row.Source.StoreName ?? "Filial yoxdur";
    public string SalesLabel => string.Create(CultureInfo.InvariantCulture, $"{_row.Source.SalesTotal:N2} AZN");
    public string TransactionsLabel => $"{_row.Source.Transactions} sənəd";
    public string ComputedLabel => $"{_row.Computed} xal";
    public string AlreadyLabel => _row.Source.AlreadyAwarded > 0 ? $"{_row.Source.AlreadyAwarded} yazılıb" : "—";
    public int ToAward => _row.ToAward;
    public string ToAwardLabel => _row.ToAward > 0 ? $"+{_row.ToAward}" : "—";
    public bool IsSelf => _row.IsSelf;

    /// <summary>Seçilə bilər: yazılacaq xal var və öz sətri deyil.</summary>
    public bool CanSelect => _row.ToAward > 0 && !_row.IsSelf;

    public string? Hint => _row.IsSelf ? "Öz xalınız — başqa təsdiqləyən yazmalıdır" : null;

    [ObservableProperty] private bool _isSelected;
}
