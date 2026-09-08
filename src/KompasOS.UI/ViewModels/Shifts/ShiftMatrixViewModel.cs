using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Shifts;

/// <summary>
/// NÖVBƏ MATRİSİ — işçi × gün planlaşdırma cədvəli (blocker #8).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="ShiftPlanningUseCase"/> tam yazılmışdı — matris oxuma, iş
/// günü/istirahət təyini, gün silmə, həftəlik toplu təyinat, münaqişə aşkarlanması — və REAL
/// Postgres repozitoriyası da DI-da qoşulmuşdu. Lakin bütün UI ağacında onu çağıran BİR fayl
/// belə yox idi. Menyudakı yeganə <c>CanManageShifts</c> elementi («Kadr Şablonu») tamam
/// başqa use-case-i açırdı — analitik təklif ekranını, növbə təyinatını yox.
/// </para>
///
/// <para>
/// <b>Praktiki nəticəsi:</b> növbə planı yalnız bazaya əl ilə SQL yazmaqla qurula bilirdi.
/// Plansız gün isə istirahət günü SAYILMIR — həmin gün üçün check-in olmasa
/// «İcazəsiz Qayıb» yazılır. Yəni ekranın olmaması sükutla cərimə doğururdu.
/// </para>
///
/// <para>
/// <b>Səlahiyyət:</b> use-case özü hər yazma əməliyyatında <c>CanManageShifts</c> tələb edir
/// və <see cref="StoreScope"/> ilə mağaza kəsimini tətbiq edir. Ekran onu TƏKRARLAMIR,
/// sadəcə düymələri gizlədir — «görmək = edə bilmək deyil», qapı use-case-dədir.
/// </para>
/// </summary>
public partial class ShiftMatrixViewModel : ObservableObject
{
    /// <summary>
    /// Matris hər dəfə TAM HƏFTƏ göstərir. Sərbəst aralıq seçimi verilsəydi, «bu 3 gün
    /// planlaşdırılıb, qalanı?» sualı ekranda görünməz qalardı — həftə sərhədi planlaşdırmanın
    /// təbii vahididir və istirahət günü qaydası da həftəlikdir.
    /// </summary>
    public const int DaysInWeek = 7;

    private readonly ShiftPlanningUseCase _shifts;
    private readonly CatalogManagementUseCase _catalog;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ShiftMatrixViewModel> _log;

    public ObservableCollection<StoreOption> Stores { get; } = new();
    public ObservableCollection<WorkModeOption> WorkModes { get; } = new();
    public ObservableCollection<ShiftRowViewModel> Rows { get; } = new();

    /// <summary>Sütun başlıqları — «B.e. 08» formatında, cari həftəyə görə.</summary>
    public ObservableCollection<string> DayHeaders { get; } = new();

    [ObservableProperty] private StoreOption? _selectedStore;
    [ObservableProperty] private WorkModeOption? _selectedWorkMode;
    [ObservableProperty] private DateTime _weekStart = StartOfWeek(DateTime.Today);
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private ShiftCellViewModel? _selectedCell;

    /// <summary>Yazma düymələri yalnız səlahiyyət olduqda görünür (use-case onsuz da yoxlayır).</summary>
    public bool CanEdit => _actor.ActorRole is SystemRole.Root or SystemRole.Ceo
                                            or SystemRole.Admin or SystemRole.HrAdmin;

    public ShiftMatrixViewModel(
        ShiftPlanningUseCase shifts,
        CatalogManagementUseCase catalog,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<ShiftMatrixViewModel> log)
    {
        _shifts = shifts ?? throw new ArgumentNullException(nameof(shifts));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _stores = stores ?? throw new ArgumentNullException(nameof(stores));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    // ─────────────── yükləmə ───────────────

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            // Növbə planı bir şirkətin sənədidir. Root sessiyasında «hansı şirkət?» sualının
            // cavabı yoxdur və cross-tenant matris qurmaq izolyasiyanı pozardı.
            StatusMessage = "Növbə matrisi bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);
            if (WorkModes.Count == 0) await LoadWorkModesAsync(scope.TenantId).ConfigureAwait(true);

            await ReloadMatrixAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SHIFT_MATRIX_LOAD_FAILED");
            StatusMessage = "Matris yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadStoresAsync(TenantScope scope)
    {
        var storeScope = _actor.CurrentStoreScope;
        var all = await _stores.ActiveStoresAsync(scope).ConfigureAwait(true);
        foreach (var kv in all.OrderBy(k => k.Value, StringComparer.CurrentCulture))
        {
            // Mağaza kəsimi BURADA da tətbiq olunur: use-case onsuz da rədd edərdi, lakin
            // əlçatmaz mağazanı siyahıda göstərmək istifadəçini «icazə yoxdur» divarına aparardı.
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreOption(kv.Key, kv.Value));
        }
        SelectedStore ??= Stores.FirstOrDefault();
    }

    private async Task LoadWorkModesAsync(Guid tenantId)
    {
        var modes = await _catalog.ListWorkModesForSelectionAsync(tenantId).ConfigureAwait(true);
        foreach (var m in modes)
            WorkModes.Add(new WorkModeOption(m.Id, m.Name));
        SelectedWorkMode ??= WorkModes.FirstOrDefault();
    }

    /// <summary>Matrisi seçilmiş mağaza və həftə üçün yenidən qurur.</summary>
    public async Task ReloadMatrixAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot) return;

        Rows.Clear();
        DayHeaders.Clear();

        var start = DateOnly.FromDateTime(WeekStart.Date);
        var end = start.AddDays(DaysInWeek - 1);
        for (var i = 0; i < DaysInWeek; i++)
            DayHeaders.Add(FormatHeader(start.AddDays(i)));

        var assignments = await _shifts.ViewMatrixAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
            start, end, SelectedStore?.Id).ConfigureAwait(true);

        var byEmployee = assignments
            .GroupBy(a => a.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(a => a.ShiftDate));

        var people = await _employees.ListActiveAsync(scope).ConfigureAwait(true);
        var visible = people
            .Where(e => SelectedStore is null || e.StoreId is null || e.StoreId == SelectedStore.Id)
            .OrderBy(e => e.FullName, StringComparer.CurrentCulture)
            .ToList();

        foreach (var person in visible)
        {
            byEmployee.TryGetValue(person.Id, out var planned);
            var cells = new List<ShiftCellViewModel>(DaysInWeek);
            for (var i = 0; i < DaysInWeek; i++)
            {
                var day = start.AddDays(i);
                ShiftAssignment? found = null;
                planned?.TryGetValue(day, out found);
                cells.Add(new ShiftCellViewModel(
                    person.Id, person.StoreId ?? SelectedStore?.Id ?? Guid.Empty, day, found));
            }
            Rows.Add(new ShiftRowViewModel(person.Id, person.FullName, person.Position, cells));
        }

        StatusMessage = Rows.Count == 0
            ? "Bu mağazada aktiv işçi yoxdur."
            : $"{Rows.Count} işçi · {start:dd.MM} – {end:dd.MM}";
    }

    // ─────────────── naviqasiya ───────────────

    [RelayCommand]
    private Task PreviousWeekAsync()
    {
        WeekStart = WeekStart.AddDays(-DaysInWeek);
        return ReloadSafelyAsync();
    }

    [RelayCommand]
    private Task NextWeekAsync()
    {
        WeekStart = WeekStart.AddDays(DaysInWeek);
        return ReloadSafelyAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => ReloadSafelyAsync();

    /// <summary>
    /// Xananı seçir. Ayrıca əmr lazımdır, çünki matris <c>ItemsControl</c> içindədir —
    /// orada <c>SelectedItem</c> anlayışı yoxdur və seçim yalnız açıq şəkildə qurula bilər.
    /// </summary>
    [RelayCommand]
    private void SelectCell(ShiftCellViewModel? cell)
    {
        SelectedCell = cell;
        if (cell is null) return;

        var row = Rows.FirstOrDefault(r => r.EmployeeId == cell.EmployeeId);
        StatusMessage = $"Seçildi: {row?.FullName ?? "işçi"} · {cell.Day:dd.MM.yyyy} · {cell.Label}";
    }

    partial void OnSelectedStoreChanged(StoreOption? value) => _ = ReloadSafelyAsync();

    // ─────────────── redaktə ───────────────

    /// <summary>Seçilmiş xanaya iş günü təyin edir.</summary>
    [RelayCommand]
    private Task AssignWorkAsync() => MutateAsync(async (cell, scope) =>
    {
        if (SelectedWorkMode is null)
            throw new InvalidOperationException("Əvvəlcə iş rejimi seçin.");

        return await _shifts.AssignWorkDayAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
            cell.EmployeeId, cell.StoreId, cell.Day, SelectedWorkMode.Id).ConfigureAwait(true);
    });

    /// <summary>Seçilmiş xananı istirahət günü edir.</summary>
    [RelayCommand]
    private Task AssignOffAsync() => MutateAsync(async (cell, scope) =>
        await _shifts.AssignOffDayAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
            cell.EmployeeId, cell.StoreId, cell.Day).ConfigureAwait(true));

    /// <summary>
    /// Planı silir. <b>Bu, istirahət günü DEYİL</b> — plansız gün üçün check-in olmasa
    /// «İcazəsiz Qayıb» yazılır, ona görə nəticə mesajında AÇIQ xəbərdarlıq verilir.
    /// </summary>
    [RelayCommand]
    private Task ClearDayAsync() => MutateAsync(async (cell, scope) =>
        await _shifts.ClearDayAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
            cell.EmployeeId, cell.StoreId, cell.Day).ConfigureAwait(true),
        successNote: "Plan silindi — DİQQƏT: plansız gün istirahət günü SAYILMIR.");

    private async Task MutateAsync(
        Func<ShiftCellViewModel, TenantScope, Task<ShiftChangeResult>> action,
        string? successNote = null)
    {
        if (SelectedCell is null) { StatusMessage = "Əvvəlcə bir xana seçin."; return; }

        var scope = _actor.CurrentScope;
        if (scope.IsRoot) { StatusMessage = "Root sessiyasında dəyişiklik mümkün deyil."; return; }

        try
        {
            IsBusy = true;
            var result = await action(SelectedCell, scope).ConfigureAwait(true);

            // Münaqişələr SÜKUTLA udulmur: məzuniyyət üst-üstə düşməsi, ardıcıl iş günü həddi
            // və sənəd uyğunsuzluğu planlayıcının GÖRMƏLİ olduğu şeylərdir.
            StatusMessage = result.Conflicts.Count > 0
                ? "Xəbərdarlıq: " + string.Join(" · ", result.Conflicts.Select(c => c.MessageAz))
                : successNote ?? "Yadda saxlanıldı.";

            await ReloadMatrixAsync().ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu əməliyyat üçün səlahiyyətiniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SHIFT_MATRIX_MUTATE_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Dəyişiklik alınmadı");
        }
        finally { IsBusy = false; }
    }

    private async Task ReloadSafelyAsync()
    {
        try
        {
            IsBusy = true;
            await ReloadMatrixAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SHIFT_MATRIX_RELOAD_FAILED");
            StatusMessage = "Matris yenilənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    // ─────────────── köməkçilər ───────────────

    /// <summary>Həftənin bazar ertəsi. ISO qaydası — Azərbaycanda iş həftəsi B.e. ilə başlayır.</summary>
    internal static DateTime StartOfWeek(DateTime day)
    {
        var diff = ((int)day.DayOfWeek + 6) % 7;   // Bazar = 0 → 6, B.e. = 1 → 0
        return day.Date.AddDays(-diff);
    }

    private static string FormatHeader(DateOnly day)
    {
        string[] names = { "B.e.", "Ç.a.", "Çərş.", "C.a.", "Cümə", "Şən.", "Bazar" };
        var index = ((int)day.DayOfWeek + 6) % 7;
        return $"{names[index]} {day.Day:00}";
    }
}

/// <summary>Matris sətri — bir işçi.</summary>
public sealed class ShiftRowViewModel
{
    public ShiftRowViewModel(Guid employeeId, string fullName, string? position, IReadOnlyList<ShiftCellViewModel> cells)
    {
        EmployeeId = employeeId;
        FullName = fullName;
        Position = position ?? string.Empty;
        Cells = cells;
    }

    public Guid EmployeeId { get; }
    public string FullName { get; }
    public string Position { get; }
    public IReadOnlyList<ShiftCellViewModel> Cells { get; }
}

/// <summary>Matris xanası — bir işçinin bir günü.</summary>
public sealed class ShiftCellViewModel
{
    public ShiftCellViewModel(Guid employeeId, Guid storeId, DateOnly day, ShiftAssignment? assignment)
    {
        EmployeeId = employeeId;
        StoreId = storeId;
        Day = day;
        Assignment = assignment;
    }

    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public DateOnly Day { get; }
    public ShiftAssignment? Assignment { get; }

    /// <summary>
    /// Üç vəziyyət — və üçüncüsü ikincidən FƏRQLİDİR: «—» plansız gündür və həmin gün üçün
    /// check-in olmasa «İcazəsiz Qayıb» yazılır, «İ» isə rəsmi istirahətdir.
    /// </summary>
    public string Label => Assignment is null ? "—" : Assignment.IsOffDay ? "İ" : "İŞ";

    public bool IsPlanned => Assignment is not null;
    public bool IsOffDay => Assignment?.IsOffDay == true;
    public bool IsWorking => Assignment?.IsWorkingDay == true;
}

/// <summary>Mağaza seçimi.</summary>
public sealed record StoreOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>İş rejimi seçimi.</summary>
public sealed record WorkModeOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}
