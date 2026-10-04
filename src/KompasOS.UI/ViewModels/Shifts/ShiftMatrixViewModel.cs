using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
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

    /// <summary>
    /// Yadda saxlanılmamış xana sayı. «YADDA SAXLA» düyməsinin mətni və aktivliyi buna
    /// bağlıdır — istifadəçi neçə dəyişikliyin gözlədiyini ekranda görməlidir, əks halda
    /// pəncərəni bağlayıb planı itirə bilər.
    /// </summary>
    [ObservableProperty] private int _pendingCount;

    /// <summary>
    /// Yükləmə nəsli — köhnəlmiş nəticəni atmaq üçün.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="LoadStoresAsync"/> içindəki <c>SelectedStore ??= …</c>
    /// <c>OnSelectedStoreChanged</c>-i tətikləyir, o isə <c>_ = ReloadSafelyAsync()</c> ilə
    /// GÖZLƏNİLMƏYƏN ikinci yükləmə başladırdı. <see cref="LoadAsync"/> isə dərhal sonra
    /// özü də <see cref="ReloadMatrixAsync"/> çağırırdı. İki yükləmə eyni anda
    /// <c>Rows.Clear()</c> edib SONRA sətir əlavə edirdi — nəticə hansı sorğunun tez
    /// qayıtmasından asılı olurdu: ya hər işçi İKİ dəfə görünürdü, ya matris boş qalırdı.
    /// Python versiyasını qeyri-sabit edən yarış-şərti sinfinin eynisidir (CLAUDE.md).
    /// </para>
    /// <para>
    /// Kilid LAZIM DEYİL: bütün mutasiyalar WPF dispatcher sapında, <c>await</c>-lər arasında
    /// baş verir. Çatışmayan şey qarşılıqlı istisna yox, KÖHNƏ NƏTİCƏNİN ATILMASI idi —
    /// istifadəçi mağazanı tez dəyişəndə ləng qayıdan birinci sorğu yenisini üzərindən
    /// yazırdı. Sayğac hər iki halı bir yerdə həll edir.
    /// </para>
    /// </summary>
    private int _loadGeneration;

    /// <summary>
    /// İlk mağaza seçimi <see cref="LoadAsync"/>-in öz yükləməsini TƏKRARLAMASIN.
    /// İstifadəçinin sonrakı seçimləri normal şəkildə yeniləmə doğurur.
    /// </summary>
    private bool _suppressStoreReload;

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

            // Mağaza/rejim siyahıları yüklənərkən ilk seçim avtomatik qoyulur — həmin
            // seçimin yeniləməsi BASTIRILIR, çünki bir neçə sətir aşağıda onsuz da tam
            // yükləmə gedir. Əks halda iki yükləmə yarışırdı (bax `_loadGeneration`).
            _suppressStoreReload = true;
            try
            {
                if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);
                if (WorkModes.Count == 0) await LoadWorkModesAsync(scope.TenantId).ConfigureAwait(true);
            }
            finally { _suppressStoreReload = false; }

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

        // Boş kataloq DƏRHAL deyilir, düymə basılana qədər gözlənilmir. Əks halda
        // istifadəçi matrisi görür, xanaya klikləyir, «İŞ GÜNÜ» basır və yalnız
        // onda səbəbi öyrənir — halbuki ekran açılan anda bilinirdi.
        if (WorkModes.Count == 0)
            _log.LogWarning(
                "WORK_MODES_EMPTY tenant={Tenant} — iş günü təyinatı mümkün deyil.", tenantId);
    }

    /// <summary>
    /// Matrisi seçilmiş mağaza və həftə üçün yenidən qurur.
    /// <para>
    /// Sətirlər ƏVVƏLCƏ yerli siyahıda qurulur və yalnız sonda — bir sinxron blokda —
    /// <see cref="Rows"/>-a köçürülür. <c>Clear()</c> edib sonra <c>await</c>-ə getmək
    /// ekranı yarımçıq vəziyyətdə qoyurdu və paralel yükləmə ilə qarışırdı.
    /// </para>
    /// </summary>
    public async Task ReloadMatrixAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot) return;

        var generation = ++_loadGeneration;

        var start = DateOnly.FromDateTime(WeekStart.Date);
        var end = start.AddDays(DaysInWeek - 1);

        var assignments = await _shifts.ViewMatrixAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
            start, end, SelectedStore?.Id).ConfigureAwait(true);

        // Bu nöqtəyə qayıdanda daha yeni yükləmə başlamış ola bilər — o halda bizim
        // nəticəmiz KÖHNƏDİR və ekrana YAZILMIR.
        if (generation != _loadGeneration) return;

        var byEmployee = assignments
            .GroupBy(a => a.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(a => a.ShiftDate));

        var people = await _employees.ListActiveAsync(scope).ConfigureAwait(true);
        if (generation != _loadGeneration) return;

        // Filialsız hesab (CEO/HR) YALNIZ şəbəkə əhatəli aktorun matrisində sətirdir — sahibin
        // 2026-09-22 qərarı, CEO-nun öz planı olur. Filiala bağlı aktora use-case onun planını
        // qəsdən QAYTARMIR (mağaza süzgəci orada təhlükəsizlik əhatəsidir); sətir göstərsəydik
        // «sətir var, plan yoxdur» olardı və menecer «İşçilər»də görmədiyi adları görərdi
        // (canlı QA, 2026-10-04: CEO və Root menecerin filial matrisində idi).
        // Filial seçilməyibsə də sətir aktorun ƏHATƏSİNDƏ qalır — əks halda seçim boş qalanda
        // (məs. menecerin filialı aktiv siyahıda deyil) filtr bütün şirkəti buraxardı.
        var storeScope = _actor.CurrentStoreScope;
        var showStoreless = storeScope.Category == StoreScopeCategory.AllStores;
        var visible = people
            .Where(e => e.StoreId is Guid sid
                ? (SelectedStore is null ? storeScope.CoversStore(sid) : sid == SelectedStore.Id)
                : showStoreless)
            .OrderBy(e => e.FullName, StringComparer.CurrentCulture)
            .ToList();

        var built = new List<ShiftRowViewModel>(visible.Count);
        foreach (var person in visible)
        {
            byEmployee.TryGetValue(person.Id, out var planned);
            var cells = new List<ShiftCellViewModel>(DaysInWeek);
            for (var i = 0; i < DaysInWeek; i++)
            {
                var day = start.AddDays(i);
                ShiftAssignment? found = null;
                planned?.TryGetValue(day, out found);
                // Mağaza `Guid?`-dir: nə işçinin öz filialı, nə də seçilmiş filial məlum
                // olmaya bilər (məsələn filiala bağlanmamış HR hesabı). Əvvəl belə hal
                // `Guid.Empty` ilə doldurulurdu və təyinat MÖVCUD OLMAYAN filiala yazılırdı
                // — indi xana açıq şəkildə «filialsız» qalır və redaktə rədd edilir
                // (bax `MutateAsync`).
                cells.Add(new ShiftCellViewModel(
                    person.Id, person.StoreId ?? SelectedStore?.Id, day, found));
            }
            // Xam kod («HR_Admin») deyil, azerbaycanca ad — bax `RoleDisplayName.ForEmployee`.
            built.Add(new ShiftRowViewModel(
                person.Id, person.FullName,
                RoleDisplayName.ForEmployee(person.Position, person.Role), cells));
        }

        // ── Yeganə sinxron yeniləmə nöqtəsi ──────────────────────────────────────────
        Rows.Clear();
        foreach (var row in built) Rows.Add(row);

        DayHeaders.Clear();
        for (var i = 0; i < DaysInWeek; i++)
            DayHeaders.Add(FormatHeader(start.AddDays(i)));

        // Seçilmiş xana köhnə siyahıdan qalırsa artıq ekrandakı obyekt DEYİL — saxlanılsa
        // redaktə görünməyən xanaya düşərdi.
        SelectedCell = null;

        // Boş iş rejimi kataloqu ekranın YARISINI işlək olmayan edir (istirahət təyin
        // olunur, iş günü OLUNMUR). Onu sətir sayının arxasında gizlətmirik — istifadəçi
        // «matris işləmir» nəticəsinə gəlməzdən əvvəl səbəbi görməlidir.
        var modeWarning = WorkModes.Count == 0
            ? " · ⚠ İş rejimi kataloqu boşdur — iş günü təyin edilə bilməz."
            : string.Empty;

        StatusMessage = Rows.Count == 0
            ? "Bu mağazada aktiv işçi yoxdur." + modeWarning
            : $"{Rows.Count} işçi · {start:dd.MM} – {end:dd.MM}{modeWarning}";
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

    partial void OnSelectedStoreChanged(StoreOption? value)
    {
        if (_suppressStoreReload) return;
        _ = ReloadSafelyAsync();
    }

    // ─────────────── redaktə ───────────────

    /// <summary>
    /// Seçilmiş xanaya iş günü QARALAMASI qoyur — bazaya YAZMIR.
    ///
    /// <para>
    /// <b>Niyə dəyişdi:</b> əvvəl hər klik ayrıca şəbəkə gedişi idi. Bir həftəni yeddi
    /// işçiyə qurmaq 49 ardıcıl sorğu deməkdir və hər birindən sonra matris tam yenidən
    /// yüklənirdi — istifadəçinin sözü ilə «proqram çox düşünür». İndi klik yalnız
    /// xananı işarələyir; yazma «YADDA SAXLA» ilə BİR dəfə baş verir.
    /// </para>
    ///
    /// <para>
    /// İş rejimi (səhər/günorta/axşam) məhz BU anda xanaya yapışdırılır, ona görə bir
    /// həftədə fərqli günlərə fərqli növbə qoymaq mümkündür — yuxarıdakı seçicini
    /// dəyişib növbəti xananı işarələmək kifayətdir.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void AssignWork()
    {
        if (!TryTakeCell(out var cell)) return;

        if (WorkModes.Count == 0)
        {
            StatusMessage = "İş rejimi kataloqu boşdur — «Kataloq İdarəetməsi» ekranından "
                + "ən azı bir iş rejimi (məs. «Səhər növbəsi 08:00–16:00») yaradın.";
            return;
        }
        if (SelectedWorkMode is null) { StatusMessage = "Əvvəlcə iş rejimi seçin."; return; }

        cell.MarkWork(SelectedWorkMode.Id, SelectedWorkMode.Name);
        AfterDraftChanged();
    }

    /// <summary>Seçilmiş xananı istirahət günü kimi işarələyir (qaralama).</summary>
    [RelayCommand]
    private void AssignOff()
    {
        if (!TryTakeCell(out var cell)) return;
        cell.MarkOff();
        AfterDraftChanged();
    }

    /// <summary>
    /// Planın silinməsini işarələyir. <b>Bu, istirahət günü DEYİL</b> — plansız gün üçün
    /// check-in olmasa «İcazəsiz Qayıb» yazılır.
    /// </summary>
    [RelayCommand]
    private void ClearDay()
    {
        if (!TryTakeCell(out var cell)) return;
        cell.MarkClear();
        AfterDraftChanged();
    }

    /// <summary>
    /// Xananın işarələnməyə hazır olduğunu yoxlayır. Filialsız işçi üçün təyinat yazıla
    /// bilməz — əvvəl belə hal `Guid.Empty` ilə bazaya düşürdü və plan heç bir filiala
    /// aid olmurdu. Səbəb QARALAMA anında deyilir, «Yadda saxla»ya qədər gözlənilmir.
    /// </summary>
    private bool TryTakeCell(out ShiftCellViewModel cell)
    {
        cell = null!;
        if (SelectedCell is null) { StatusMessage = "Əvvəlcə bir xana seçin."; return false; }
        if (_actor.CurrentScope.IsRoot)
        {
            StatusMessage = "Root sessiyasında dəyişiklik mümkün deyil.";
            return false;
        }
        if (SelectedCell.StoreId is null)
        {
            StatusMessage = "Bu işçi heç bir filiala bağlı deyil — əvvəlcə filial təyin edin.";
            return false;
        }
        cell = SelectedCell;
        return true;
    }

    private void AfterDraftChanged()
    {
        PendingCount = Rows.SelectMany(r => r.Cells).Count(c => c.HasDraft);
        StatusMessage = PendingCount == 0
            ? "Yadda saxlanılmamış dəyişiklik yoxdur."
            : $"{PendingCount} dəyişiklik gözləyir — «YADDA SAXLA» ilə təsdiqləyin.";
    }

    /// <summary>
    /// Bütün qaralamaları BİR gedişdə yazır.
    ///
    /// <para>
    /// Matris yalnız SONDA bir dəfə yenilənir. Əvvəl hər xanadan sonra tam yenidən
    /// yüklənirdi — həftəlik plan qurarkən ekran onlarla dəfə sıfırlanırdı.
    /// </para>
    ///
    /// <para>
    /// <b>Uğursuz sətir qaralamanı SİLMİR:</b> yazıla bilməyən xana işarəli qalır ki,
    /// istifadəçi nəyin keçmədiyini görsün və təkrar cəhd edə bilsin. Sükutla təmizləsək,
    /// «yadda saxladım» təəssüratı yaranar, plan isə natamam qalardı.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task SaveChangesAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot) { StatusMessage = "Root sessiyasında dəyişiklik mümkün deyil."; return; }

        var drafts = Rows.SelectMany(r => r.Cells).Where(c => c.HasDraft).ToList();
        if (drafts.Count == 0) { StatusMessage = "Yadda saxlanılmamış dəyişiklik yoxdur."; return; }

        var ok = 0;
        var conflicts = new List<string>();
        var failures = new List<string>();

        try
        {
            IsBusy = true;
            foreach (var cell in drafts)
            {
                if (cell.StoreId is not Guid storeId) continue;
                try
                {
                    var result = cell.Draft switch
                    {
                        ShiftCellDraft.Work => await _shifts.AssignWorkDayAsync(
                            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
                            cell.EmployeeId, storeId, cell.Day,
                            cell.DraftWorkModeId!.Value).ConfigureAwait(true),
                        ShiftCellDraft.Off => await _shifts.AssignOffDayAsync(
                            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
                            cell.EmployeeId, storeId, cell.Day).ConfigureAwait(true),
                        _ => await _shifts.ClearDayAsync(
                            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId,
                            cell.EmployeeId, storeId, cell.Day).ConfigureAwait(true),
                    };

                    ok++;
                    cell.ClearDraft();
                    foreach (var c in result.Conflicts) conflicts.Add(c.MessageAz);
                }
                catch (Exception ex)
                {
                    // Bir xananın uğursuzluğu QALANLARI dayandırmır: yarımçıq həftə
                    // buraxmaqdansa nə qədər mümkündürsə o qədər yazmaq daha yaxşıdır,
                    // uğursuzlar isə işarəli qalır.
                    _log.LogWarning(ex, "SHIFT_SAVE_CELL_FAILED day={Day}", cell.Day);
                    failures.Add($"{cell.Day:dd.MM}: {UserFacingError.Describe(ex, "yazılmadı")}");
                }
            }

            await ReloadMatrixAsync().ConfigureAwait(true);
            AfterDraftChanged();

            var parts = new List<string> { $"{ok} dəyişiklik yazıldı" };
            if (failures.Count > 0) parts.Add($"{failures.Count} uğursuz");
            if (conflicts.Count > 0) parts.Add("xəbərdarlıq: " + string.Join(" · ", conflicts.Distinct()));
            StatusMessage = string.Join(" · ", parts);

            if (failures.Count > 0)
            {
                KompasDialog.Show(
                    string.Join(Environment.NewLine, failures), "Növbə planı",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu əməliyyat üçün səlahiyyətiniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SHIFT_SAVE_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Yadda saxlanmadı");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Bütün qaralamaları atır — matris yenidən oxunmur, yalnız işarələr silinir.</summary>
    [RelayCommand]
    private void DiscardChanges()
    {
        foreach (var cell in Rows.SelectMany(r => r.Cells)) cell.ClearDraft();
        AfterDraftChanged();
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

/// <summary>Xananın YADDA SAXLANILMAMIŞ niyyəti.</summary>
public enum ShiftCellDraft
{
    /// <summary>Dəyişiklik yoxdur — xana bazadakı vəziyyəti göstərir.</summary>
    None = 0,
    /// <summary>İş günü təyin ediləcək (<see cref="ShiftCellViewModel.DraftWorkModeId"/> ilə).</summary>
    Work = 1,
    /// <summary>İstirahət günü təyin ediləcək.</summary>
    Off = 2,
    /// <summary>Mövcud plan silinəcək.</summary>
    Clear = 3,
}

/// <summary>
/// Matris xanası — bir işçinin bir günü.
///
/// <para>
/// <b>Qaralama modeli (2026-09-21):</b> klik artıq bazaya yazmır, yalnız bu xanada
/// niyyəti saxlayır. Yazma «YADDA SAXLA» ilə BİR gedişdə olur. Səbəb: həftəlik plan
/// qurarkən hər xana ayrıca şəbəkə gedişi + tam matris yenilənməsi demək idi.
/// </para>
/// </summary>
public sealed partial class ShiftCellViewModel : ObservableObject
{
    public ShiftCellViewModel(Guid employeeId, Guid? storeId, DateOnly day, ShiftAssignment? assignment)
    {
        EmployeeId = employeeId;
        StoreId = storeId;
        Day = day;
        Assignment = assignment;
    }

    [ObservableProperty] private ShiftCellDraft _draft;
    [ObservableProperty] private Guid? _draftWorkModeId;
    [ObservableProperty] private string? _draftWorkModeName;

    partial void OnDraftChanged(ShiftCellDraft value)
    {
        OnPropertyChanged(nameof(HasDraft));
        OnPropertyChanged(nameof(Label));
    }

    partial void OnDraftWorkModeNameChanged(string? value) => OnPropertyChanged(nameof(Label));

    /// <summary>Bu xanada yazılmamış dəyişiklik varmı.</summary>
    public bool HasDraft => Draft != ShiftCellDraft.None;

    /// <summary>İş günü qaralaması — seçilmiş rejim xanaya YAPIŞDIRILIR.</summary>
    public void MarkWork(Guid workModeId, string workModeName)
    {
        DraftWorkModeId = workModeId;
        DraftWorkModeName = workModeName;
        Draft = ShiftCellDraft.Work;
    }

    public void MarkOff()
    {
        DraftWorkModeId = null;
        DraftWorkModeName = null;
        Draft = ShiftCellDraft.Off;
    }

    public void MarkClear()
    {
        DraftWorkModeId = null;
        DraftWorkModeName = null;
        Draft = ShiftCellDraft.Clear;
    }

    public void ClearDraft()
    {
        DraftWorkModeId = null;
        DraftWorkModeName = null;
        Draft = ShiftCellDraft.None;
    }

    /// <summary>
    /// Rejimin qısa göstəricisi: adın İLK sözünün ilk hərfi («Səhər növbəsi» → «S»).
    /// Xana 40px-dir, tam ad sığmır; hərf isə hansı növbənin seçildiyini bir baxışda verir.
    /// </summary>
    private string DraftBadge =>
        string.IsNullOrWhiteSpace(DraftWorkModeName) ? "İŞ" : DraftWorkModeName!.Trim()[..1].ToUpperInvariant();

    public Guid EmployeeId { get; }

    /// <summary>
    /// İşçinin filialı — <c>null</c> ola bilər (filiala bağlanmamış hesab). Əvvəl bu hal
    /// <c>Guid.Empty</c> ilə doldurulurdu, yəni mövcud olmayan filiala plan yazılırdı.
    /// </summary>
    public Guid? StoreId { get; }
    public DateOnly Day { get; }
    public ShiftAssignment? Assignment { get; }

    /// <summary>
    /// Üç vəziyyət — və üçüncüsü ikincidən FƏRQLİDİR: «—» plansız gündür və həmin gün üçün
    /// check-in olmasa «İcazəsiz Qayıb» yazılır, «İ» isə rəsmi istirahətdir.
    /// </summary>
    public string Label => Draft switch
    {
        // Nöqtə qaralamanı bildirir: eyni xana «yazılıb» və «yazılacaq» hallarında
        // fərqli görünməlidir, əks halda istifadəçi nəyin saxlanıldığını bilmir.
        ShiftCellDraft.Work => DraftBadge + "•",
        ShiftCellDraft.Off => "İ•",
        ShiftCellDraft.Clear => "—•",
        _ => Assignment is null ? "—" : Assignment.IsOffDay ? "İ" : "İŞ",
    };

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
