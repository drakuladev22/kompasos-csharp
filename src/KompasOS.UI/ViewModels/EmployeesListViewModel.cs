using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Employees;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// İşçilər siyahısı — HR/Admin/CEO/Root üçün (bax <see cref="ICurrentActorContext"/>).
/// <para>
/// <b>Bilinən boşluq:</b> <see cref="IEmployeeDirectory.ListActiveAsync"/> yalnız AKTİV
/// işçiləri qaytarır (SQL həmişə <c>WHERE is_active = TRUE</c>) — «məzuniyyətdə/işdən
/// çıxarılıb» dəyərləri bu axından struktur olaraq görünə bilməz, ona görə BURADA
/// göstərilmir (uydurmaq əvəzinə).
/// </para>
/// <para>
/// <b>2026-09-21 — «Mağaza» sütunu XAM GUID göstərirdi.</b> Kod
/// <c>id.ToString("N")[..8]</c> yazırdı və istifadəçi cədvəldə «0C479900» görürdü;
/// üstəlik sütun monospace şriftlə verilmişdi, yəni terminal çıxışı kimi oxunurdu.
/// Filial adları onsuz da <see cref="IBenchmarkMetricProvider.ActiveStoresAsync"/>-dan
/// gəlir (eyni port <c>BulkOperationsViewModel</c> və <c>TransferApprovalViewModel</c>-də
/// işlənir) — indi buradan da oxunur. Ad tapılmasa qısa ID FALLBACK olaraq QALIR:
/// boş xana «filialı yoxdur» kimi səhv oxunardı.
/// </para>
/// <para>
/// <b>«Vəzifə» sütunu da xam idi:</b> <c>e.Position</c> bazadakı KODdur («HR_Admin»).
/// İndi <see cref="RoleDisplayName.Describe"/>-dan keçir — tanınmayan custom vəzifə
/// kodun özü ilə qalır.
/// </para>
/// </summary>
public partial class EmployeesListViewModel : ObservableObject
{
    private const string AllPositionsLabel = "Bütün vəzifələr";
    private const string AllStoresLabel = "Bütün mağazalar";
    private const string NoStoreLabel = "Təyin edilməyib";

    private readonly IEmployeeDirectory _directory;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly IEmployeeFormLauncher _form;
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

    /// <summary>
    /// Sağ paneldə göstərilən işçi — siyahıda sətrə basılanda təyin olunur.
    ///
    /// <para>
    /// «Seçilmiş sətir» və «panel açıqdır» İKİ ayrı vəziyyətdir: istifadəçi paneli
    /// bağlayanda sətir seçili QALIR (hansı sətrə baxdığı görünsün), panel isə bağlanır.
    /// Tək bayraqla işləsəydik bağlamaq seçimi də sıfırlayardı və siyahıda yer itərdi.
    /// </para>
    /// </summary>
    [ObservableProperty] private EmployeeRowViewModel? _selectedEmployee;

    /// <summary>Sağ detal paneli açıqdırmı.</summary>
    [ObservableProperty] private bool _isProfilePaneOpen;


    /// <summary>Filial ID → ad. Hər yükləmədə yenilənir; boş qalsa qısa ID göstərilir.</summary>
    private readonly Dictionary<Guid, string> _storeNames = new();

    public EmployeesListViewModel(
        IEmployeeDirectory directory,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        IEmployeeFormLauncher form,
        ILogger<EmployeesListViewModel> log)
    {
        _directory = directory;
        _stores = stores;
        _actor = actor;
        _form = form;
        _log = log;
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏT»: səlahiyyəti olmayan istifadəçi «Yeni işçi» düyməsini SÖNÜK
    /// görmür — düymə vizual ağacda ÜMUMİYYƏTLƏ olmur. Əsl qapı
    /// <c>UserManagementUseCase.CreateEmployeeAsync</c>-dədir.
    /// </summary>
    public bool CanCreateEmployees => _actor.HasPermission(Permission.CanManageEmployees);

    /// <summary>Boş vəziyyət kartındakı düymə də eyni qaydaya tabedir (mətn <c>null</c> = düymə yoxdur).</summary>
    public string? CreateActionText => CanCreateEmployees ? "Yeni işçi əlavə et" : null;

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            // ConfigureAwait(true) — davamı UI thread-də qalır (ObservableCollection UI-only).
            var list = await ListVisibleAsync().ConfigureAwait(true);
            await LoadStoreNamesAsync().ConfigureAwait(true);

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
                : // Daxili anlayışlar («RLS», «DB») istifadəçi mətnindən ÇIXARILDI: mağaza meneceri
            // onlarla nə edəcəyini bilmir. Səbəb jurnalda qalır.
            "İşçi siyahısı boşdur — bu şirkət üçün hələ işçi əlavə edilməyib.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Aktorun GÖRDÜYÜ işçilər — filial sahəsi üzrə.
    /// <para>
    /// Əvvəl siyahı həmişə bütün şirkəti göstərirdi: mağaza meneceri başqa filialın
    /// işçisini, CEO-nu və «Bütün mağazalar» süzgəcini görürdü (canlı QA, 2026-09-26).
    /// Filial səviyyəli aktor üçün hər filial AYRICA soruşulur (<c>ListActiveByStoreAsync</c>):
    /// şirkət siyahısı <c>LIMIT 200</c> ilə bağlıdır və onu client-də süzmək böyük şəbəkədə
    /// menecerin öz işçilərini sükutla düşürərdi. Menecerin filialı adətən 1–2-dir.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<EmployeeSummary>> ListVisibleAsync()
    {
        var storeScope = _actor.CurrentStoreScope;
        if (storeScope.Category == StoreScopeCategory.AllStores)
            return await _directory.ListActiveAsync(_actor.CurrentScope).ConfigureAwait(true);

        var visible = new List<EmployeeSummary>();
        try
        {
            foreach (var storeId in storeScope.StoreIds)
                visible.AddRange(await _directory.ListActiveByStoreAsync(_actor.CurrentScope, storeId).ConfigureAwait(true));
        }
        catch (NotSupportedException ex)
        {
            // Adapter filial sorğusunu bilmirsə şirkət siyahısı süzülür — boş siyahıdan yaxşıdır.
            _log.LogDebug(ex, "EMPLOYEES_STORE_PORT_MISSING");
            var all = await _directory.ListActiveAsync(_actor.CurrentScope).ConfigureAwait(true);
            return all.Where(e => e.StoreId is Guid s && storeScope.CoversStore(s)).ToList();
        }
        return visible.GroupBy(e => e.Id).Select(g => g.First()).ToList();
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

    /// <summary>
    /// Filial adlarını oxuyur. Uğursuzluq siyahını BLOKLAMIR — ad olmasa qısa ID
    /// göstərilir, işçi siyahısının özü isə görünməyə davam edir.
    /// </summary>
    private async Task LoadStoreNamesAsync()
    {
        try
        {
            var all = await _stores.ActiveStoresAsync(_actor.CurrentScope).ConfigureAwait(true);
            _storeNames.Clear();
            foreach (var kv in all) _storeNames[kv.Key] = kv.Value;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "STORE_NAMES_UNAVAILABLE — «Mağaza» sütunu ID göstərəcək.");
        }
    }

    /// <summary>
    /// Vəzifə adı. <c>e.Position</c> bazadakı KODdur («HR_Admin», «MAGAZA_MENECERI») —
    /// <see cref="RoleDisplayName.Describe"/> onu azərbaycancaya çevirir, tanımırsa
    /// kodun özünü qaytarır (custom vəzifələr belə qorunur).
    /// </summary>
    private static string DisplayPosition(EmployeeSummary e) =>
        RoleDisplayName.ForEmployee(e.Position, e.Role);

    /// <summary>
    /// Filial adı. Ad kataloqda yoxdursa qısa ID FALLBACK olaraq qalır — boş xana
    /// «filialı yoxdur» kimi səhv oxunardı, halbuki filial var, sadəcə adı gəlməyib.
    /// </summary>
    private string DisplayStore(EmployeeSummary e)
    {
        if (e.StoreId is not Guid id) return NoStoreLabel;
        return _storeNames.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : id.ToString("N")[..8].ToUpperInvariant();
    }

    /// <summary>
    /// «Yeni işçi» modalını açır və uğurdan sonra siyahını yeniləyir.
    /// <para>
    /// Ləğv edilibsə HEÇ NƏ dəyişmir — nə status mətni, nə də yenidən yükləmə. «Ləğv etdim,
    /// amma nəsə oldu» ən çaşdırıcı haldır.
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreateEmployee))]
    private async Task CreateEmployeeAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            var createdName = await _form.ShowCreateAsync();
            if (createdName is null) return;

            await LoadAsync();
            // LoadAsync öz status mətnini yazır — nəticə ondan SONRA göstərilir.
            StatusMessage = $"«{createdName}» yaradıldı — siyahı yeniləndi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Yeni işçi forması açılmadı");
            // «Log-a baxın» istifadəçiyə heç nə demir — səbəb mətni göstərilir.
            StatusMessage = UserFacingError.Describe(ex, "Yeni işçi forması açılmadı");
        }
        finally { IsBusy = false; }
    }

    private bool CanCreateEmployee() => CanCreateEmployees;

    /// <summary>
    /// Sətrə basılanda sağ detal paneli açılır.
    ///
    /// <para>
    /// <b>Niyə belə:</b> əvvəl başqasının profili «Profil» ekranındakı açılan siyahıdan
    /// seçilirdi. 100–150 nəfərdə hemin siyahı işləmir: axtarış, vəzifə/mağaza süzgəci və
    /// eyniadlıları ayırd edən sütun yoxdur. Bu ekranda üçü də onsuz da var — ona görə
    /// profil məhz buradan açılır.
    /// </para>
    ///
    /// <para>
    /// İcazə qapısı burada TƏKRARLANMIR: profil məzmununu <c>EmployeeProfileUseCase</c>
    /// qurur və rədd halında panel «İcazə yoxdur» yazır. Burada ikinci yoxlama qoysaydıq,
    /// eyni qaydanın köhnələ bilən nüsxəsi yaranardı.
    /// </para>
    /// </summary>
    partial void OnSelectedEmployeeChanged(EmployeeRowViewModel? value)
    {
        if (value is null) return;

        // Panelin MƏZMUNUNU ekran doldurur (bax `EmployeesListView` konstruktoru) —
        // burada yalnız «açıq/qapalı» vəziyyəti var.
        IsProfilePaneOpen = true;
    }

    /// <summary>
    /// Paneli bağlayır. Seçilmiş sətir QALIR — istifadəçi siyahıda yerini itirməsin.
    /// </summary>
    [RelayCommand]
    private void CloseProfilePane() => IsProfilePaneOpen = false;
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
