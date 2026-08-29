using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// İşçilər siyahısı — HR/Admin/CEO/Root üçün (bax <see cref="ICurrentActorContext"/>).
/// <para>
/// <b>Bilinən boşluq (team-lead-ə eskalasiya edilib, domain-p1 təsdiqlədi):</b>
/// <see cref="IEmployeeDirectory.ListActiveAsync"/> yalnız AKTİV işçiləri qaytarır (SQL həmişə
/// <c>WHERE is_active = TRUE</c>) — "məzuniyyətdə/işdən çıxarılıb" dəyərləri bu axından struktur
/// olaraq görünə bilməz, ona görə BURADA göstərilmir (uydurmaq əvəzinə). <see cref="EmployeeSummary.StoreId"/>
/// indi mövcuddur, amma infrastruktur tərəfi (<c>SupabaseEmployeeDirectory</c>) hələ onu DB-dən
/// doldurmur — "Mağaza" sütunu buna görə hələ hamıda "Təyin edilməyib" göstərə bilər.
/// </para>
/// </summary>
public partial class EmployeesListViewModel : ObservableObject
{
    private const string AllPositionsLabel = "Bütün vəzifələr";
    private const string AllStoresLabel = "Bütün mağazalar";
    private const string NoStoreLabel = "Təyin edilməyib";

    private readonly IEmployeeDirectory _directory;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<EmployeesListViewModel> _log;
    private readonly List<EmployeeSummary> _all = new();

    public ObservableCollection<EmployeeRowViewModel> Employees { get; } = new();
    public ObservableCollection<string> PositionFilters { get; } = new();
    public ObservableCollection<string> StoreFilters { get; } = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _selectedPositionFilter = AllPositionsLabel;
    [ObservableProperty] private string _selectedStoreFilter = AllStoresLabel;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public EmployeesListViewModel(IEmployeeDirectory directory, ICurrentActorContext actor, ILogger<EmployeesListViewModel> log)
    {
        _directory = directory;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            // ConfigureAwait(true) — davamı UI thread-də qalır (ObservableCollection UI-only).
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);

            _all.Clear();
            _all.AddRange(list);

            var previousPositionFilter = SelectedPositionFilter;
            PositionFilters.Clear();
            PositionFilters.Add(AllPositionsLabel);
            foreach (var p in list.Select(DisplayPosition).Distinct().OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase))
                PositionFilters.Add(p);
            SelectedPositionFilter = PositionFilters.Contains(previousPositionFilter) ? previousPositionFilter : AllPositionsLabel;

            var previousStoreFilter = SelectedStoreFilter;
            StoreFilters.Clear();
            StoreFilters.Add(AllStoresLabel);
            foreach (var s in list.Select(DisplayStore).Distinct().OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase))
                StoreFilters.Add(s);
            SelectedStoreFilter = StoreFilters.Contains(previousStoreFilter) ? previousStoreFilter : AllStoresLabel;

            ApplyFilter();
            StatusMessage = list.Count > 0
                ? $"{list.Count} aktiv işçi tapıldı."
                : "İşçi siyahısı boşdur (RLS və ya boş DB ola bilər).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedPositionFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedStoreFilterChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        Employees.Clear();
        var search = SearchText?.Trim();
        foreach (var e in _all)
        {
            if (!string.IsNullOrEmpty(search) && e.FullName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (SelectedPositionFilter != AllPositionsLabel && DisplayPosition(e) != SelectedPositionFilter)
                continue;
            if (SelectedStoreFilter != AllStoresLabel && DisplayStore(e) != SelectedStoreFilter)
                continue;
            Employees.Add(new EmployeeRowViewModel(e, DisplayPosition(e), DisplayStore(e)));
        }
    }

    private static string DisplayPosition(EmployeeSummary e) => e.Position ?? RoleNameAz(e.Role);

    /// <summary>Mağaza adı kataloqu yoxdur (bax sinif başlığı) — qısa ID göstərilir.</summary>
    private static string DisplayStore(EmployeeSummary e) =>
        e.StoreId is Guid id ? id.ToString("N")[..8].ToUpperInvariant() : NoStoreLabel;

    private static string RoleNameAz(SystemRole role) => role switch
    {
        SystemRole.Root => "Root",
        SystemRole.Ceo => "CEO",
        SystemRole.Admin => "Admin",
        SystemRole.HrAdmin => "HR Admin",
        SystemRole.StoreManager => "Mağaza Meneceri",
        SystemRole.CameraOperator => "Kamera Nəzarətçisi",
        SystemRole.Seller => "Satıcı",
        _ => role.ToString(),
    };

    /// <summary>Real "Yeni işçi" forması növbəti iterasiyada gəlir (komanda başçısının tapşırığı) —
    /// indi yalnız bildiriş.</summary>
    [RelayCommand]
    private void CreateEmployee()
    {
        MessageBox.Show(
            "Yeni işçi formu hələ hazır deyil — bu funksiya növbəti iterasiyada əlavə olunacaq.",
            "Tezliklə",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}

/// <summary>Bir işçi sətrinin göstərim modeli (Ad/Vəzifə/Mağaza əvvəlcədən hesablanıb).</summary>
public sealed class EmployeeRowViewModel
{
    public EmployeeRowViewModel(EmployeeSummary employee, string displayPosition, string displayStore)
    {
        Employee = employee;
        DisplayPosition = displayPosition;
        DisplayStore = displayStore;
    }

    public EmployeeSummary Employee { get; }
    public string FullName => Employee.FullName;
    public string DisplayPosition { get; }
    public string DisplayStore { get; }
}
