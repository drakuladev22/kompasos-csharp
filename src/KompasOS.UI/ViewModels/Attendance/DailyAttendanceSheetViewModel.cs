using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Attendance;

/// <summary>
/// SPEC bölmə 3 — Gündəlik Mağaza Tabeli ekranı (Mağaza Menecerinin əsas gündəlik işi).
///
/// <para>
/// <b>Ekran statusu DƏYİŞDİRMİR.</b> Menecerin edə biləcəyi üç şey var: sətrə qeyd yazmaq,
/// tabeli imzalamaq, imzanı iki şəxs təsdiqi ilə geri almaq. «Bu adamı GƏLDİ elə» düyməsi
/// QƏSDƏN yoxdur — status yalnız Morning Check-in və icazə qeydlərindən çıxarılır, əks halda
/// tabel davamiyyət faktının ÜZƏRİNƏ yazılan sərbəst sənədə çevrilər və cərimə/maaş
/// hesablamasının əsası itərdi.
/// </para>
/// </summary>
public sealed partial class DailyAttendanceSheetViewModel : ObservableObject
{
    private readonly DailyAttendanceSheetUseCase _sheets;
    private readonly IBenchmarkMetricProvider _storeDirectory;
    private readonly IEmployeeDirectory _employees;
    private readonly PinAuthUseCase _pinAuth;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DailyAttendanceSheetViewModel> _log;

    /// <summary>Ad axtarışı üçün <c>employeeId → ad</c>; hər yükləmədə yenilənir.</summary>
    private readonly Dictionary<Guid, string> _employeeNames = new();

    /// <summary>
    /// Yükləmə nəsli. Mağaza/tarix seçimi dəyişəndə yeni yükləmə başlayır, KÖHNƏSİ isə hələ
    /// <c>await</c>-də ola bilər — nəticə gələndə o artıq KÖHNƏLMİŞ olur.
    /// <para>
    /// <b>Niyə vacibdir:</b> hər ikisi eyni <see cref="Lines"/> kolleksiyasını doldurur.
    /// Nəslə baxılmasaydı, gec qayıdan köhnə sorğu yeni seçimin sətirlərinin ÜSTÜNƏ öz
    /// sətirlərini yazardı — istifadəçi B mağazasını seçib A mağazasının tabelini görərdi
    /// və HEÇ BİR xəta görünməzdi. (Python versiyasında məhz bu sinif səhvlər sistemi
    /// qeyri-sabit etmişdi — CLAUDE.md.)
    /// </para>
    /// <para>
    /// Y-18: naxış burada yazılmışdı, indi isə <see cref="LoadGeneration"/>-a çıxarılıb və
    /// 12 başqa ekranda da işlədilir. Bu ekran da həmin TƏK nüsxəni işlədir ki, layihədə
    /// eyni məsələnin iki fərqli həlli qalmasın.
    /// </para>
    /// </summary>
    private readonly LoadGeneration _loads = new();

    /// <summary>
    /// Mağaza siyahısı ilk dəfə doldurulanda seçim təyinatı avtomatik yenidən yükləmə
    /// tetikləyir; halbuki <see cref="LoadAsync"/> onsuz da yükləməni ÖZÜ çağıracaq.
    /// Bu bayraq həmin ikiqat işi kəsir.
    /// </summary>
    private bool _suppressAutoReload;

    public DailyAttendanceSheetViewModel(
        DailyAttendanceSheetUseCase sheets,
        IBenchmarkMetricProvider storeDirectory,
        IEmployeeDirectory employees,
        PinAuthUseCase pinAuth,
        ICurrentActorContext actor,
        ILogger<DailyAttendanceSheetViewModel> log)
    {
        _sheets = sheets;
        _storeDirectory = storeDirectory;
        _employees = employees;
        _pinAuth = pinAuth;
        _actor = actor;
        _log = log;

        // Defolt gün — BUGÜN. Lokal tarix yalnız SEÇİCİNİ doldurur; «gün bitdimi» qərarı
        // server saatı və mağazanın qurşağı ilə fakt provayderində verilir.
        _selectedDate = DateTime.Today;
    }

    // ─────────────────────────── vəziyyət ───────────────────────────

    public ObservableCollection<StoreOption> Stores { get; } = new();
    public ObservableCollection<SheetLineRow> Lines { get; } = new();

    [ObservableProperty] private StoreOption? _selectedStore;
    [ObservableProperty] private DateTime _selectedDate;
    [ObservableProperty] private SheetLineRow? _selectedLine;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _managerNote = string.Empty;

    [ObservableProperty] private bool _hasSheet;
    [ObservableProperty] private bool _isConfirmed;
    [ObservableProperty] private string _confirmationText = "—";
    [ObservableProperty] private int _mismatchCount;
    [ObservableProperty] private int _workedCount;
    [ObservableProperty] private string _mismatchSummary = "—";

    /// <summary>«Görmək = səlahiyyət» qapısı — fərdi grant/revoke daxil.</summary>
    public bool CanFill => _actor.HasPermission(Permission.CanFillDailyAttendance);

    /// <summary>Xəbərdarlıq kartının rəngi/ikonu üçün — XAML-də hesablama aparılmasın deyə.</summary>
    public bool HasMismatches => MismatchCount > 0;

    partial void OnMismatchCountChanged(int value) => OnPropertyChanged(nameof(HasMismatches));

    /// <summary>İmzalanmamış tabeldə redaktə mümkündür. Komanda guard-larının qapısı.</summary>
    public bool CanEdit => CanFill && HasSheet && !IsConfirmed;

    /// <summary>
    /// Y-58 — <b>VƏZİYYƏT</b> qapısı, icazə qapısı DEYİL.
    ///
    /// <para>
    /// Ekranda əvvəl tək <see cref="CanEdit"/> vardı və o, XAML-də <c>IsEnabled</c>-ə
    /// bağlanmışdı. Bu, İKİ fərqli şeyi bir yerə yığırdı: «bu istifadəçiyə tabel doldurmaq
    /// İCAZƏSİ var?» (<see cref="CanFill"/>) və «tabel HAZIRDA redaktə oluna bilər?»
    /// (yüklənib və hələ imzalanmayıb). Nəticədə icazəsi olmayan istifadəçi bütün yazma
    /// sahələrini boz halda GÖRÜRDÜ — CLAUDE.md-nin «even in a disabled state» qadağası.
    /// </para>
    ///
    /// <para>
    /// İndi bölünüb: İCAZƏ qapısı <c>Visibility</c>-yə (<see cref="CanFill"/>,
    /// <see cref="ShowConfirmAction"/>, <see cref="ShowReopenAction"/>), VƏZİYYƏT qapısı isə
    /// <c>IsEnabled</c>-ə (bu xassə) gedir. İcazəsi OLAN, amma tabeli hələ yüklənməmiş
    /// menecerə düymələrin boz görünməsi düzgündür — orada gizlətmək «düymə itdi» kimi
    /// qarışıq olardı.
    /// </para>
    /// </summary>
    public bool CanEditNow => HasSheet && !IsConfirmed;

    /// <summary>«Tabeli təsdiqlə» — icazə + hələ imzalanmamış olması.</summary>
    public bool ShowConfirmAction => CanFill && !IsConfirmed;

    /// <summary>«Təsdiqi geri al» — icazə + imzalanmış olması (dual control ayrıca tələb olunur).</summary>
    public bool ShowReopenAction => CanFill && IsConfirmed;

    partial void OnHasSheetChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanEditNow));
    }

    partial void OnIsConfirmedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanEditNow));
        OnPropertyChanged(nameof(ShowConfirmAction));
        OnPropertyChanged(nameof(ShowReopenAction));
    }

    partial void OnSelectedStoreChanged(StoreOption? value)
    {
        if (!_suppressAutoReload) _ = ReloadSafeAsync();
    }

    partial void OnSelectedDateChanged(DateTime value)
    {
        if (!_suppressAutoReload) _ = ReloadSafeAsync();
    }

    // ─────────────────────────── yükləmə ───────────────────────────

    public async Task LoadAsync()
    {
        if (!CanFill)
        {
            // Normalda bura çatılmır (route policy qapını bağlayır) — səlahiyyəti sonradan
            // geri alınmış açıq sessiya üçün fail-closed davranış.
            StatusMessage = "«can_fill_daily_attendance» səlahiyyəti yoxdur.";
            return;
        }

        try
        {
            IsBusy = true;
            await LoadStoresAsync();
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Gündəlik tabel ekranı yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex, "Yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Mağaza siyahısı aktorun <see cref="StoreScope"/>-una görə süzülür — Mağaza Meneceri
    /// başqa filialın tabelini seçim siyahısında GÖRMÜR.
    /// </summary>
    private async Task LoadStoresAsync()
    {
        Stores.Clear();
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Tabel bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        var storeScope = _actor.CurrentStoreScope;
        var stores = await _storeDirectory.ActiveStoresAsync(scope);
        foreach (var kv in stores.OrderBy(kv => kv.Value, StringComparer.CurrentCulture))
        {
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreOption(kv.Key, kv.Value));
        }

        // İlk seçim yükləmə TETİKLƏMİR — çağıran `LoadAsync` onsuz da dərhal `ReloadAsync`
        // edir və iki paralel yükləmə eyni `Lines` kolleksiyasını doldurardı.
        _suppressAutoReload = true;
        try { SelectedStore ??= Stores.FirstOrDefault(); }
        finally { _suppressAutoReload = false; }

        if (Stores.Count == 0)
            StatusMessage = "Səlahiyyətinizə düşən aktiv mağaza tapılmadı.";
    }

    /// <summary>Seçim dəyişikliyindən gələn «atəşlə-unut» yenidən yükləmə.</summary>
    private async Task ReloadSafeAsync()
    {
        try { await ReloadAsync(); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tabel yenidən yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex, "Yüklənmədi");
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try { IsBusy = true; await ReloadAsync(); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tabel yenilənmədi");
            StatusMessage = UserFacingError.Describe(ex, "Yenilənmədi");
        }
        finally { IsBusy = false; }
    }

    private async Task ReloadAsync()
    {
        var load = _loads.Begin();

        Lines.Clear();
        HasSheet = false;

        if (SelectedStore is null || !CanFill) return;

        var scope = _actor.CurrentScope;
        var storeId = SelectedStore.Id;
        var date = DateOnly.FromDateTime(SelectedDate);

        await LoadEmployeeNamesAsync();
        var sheet = await _sheets.OpenAsync(scope, storeId, date);

        // Gözləmə müddətində istifadəçi başqa mağaza/tarix seçibsə bu nəticə köhnəlmişdir.
        if (load.IsStale) return;
        Apply(sheet);
    }

    private async Task LoadEmployeeNamesAsync()
    {
        _employeeNames.Clear();
        foreach (var e in await _employees.ListActiveAsync(_actor.CurrentScope))
            _employeeNames[e.Id] = e.FullName;
    }

    private void Apply(DailyAttendanceSheet sheet)
    {
        Lines.Clear();
        foreach (var line in sheet.Lines)
        {
            _employeeNames.TryGetValue(line.EmployeeId, out var name);
            Lines.Add(new SheetLineRow(
                line.EmployeeId,
                // Adı tapılmayan işçi GİZLƏDİLMİR — reyestrdən çıxarılmış, amma həmin gün
                // qeydi olan adam məhz menecerin görməli olduğu haldır.
                name ?? $"(naməlum işçi · {line.EmployeeId.ToString()[..8]})",
                StatusTextAz(line.AutoStatus),
                line.PlannedOff,
                line.LateMinutes,
                line.HasMismatch,
                line.ManagerNote));
        }

        HasSheet = true;
        IsConfirmed = sheet.IsConfirmed;
        ManagerNote = sheet.ManagerNote ?? string.Empty;
        MismatchCount = sheet.MismatchCount;
        WorkedCount = sheet.WorkedCount;

        MismatchSummary = MismatchCount == 0
            ? "Plan ilə fakt arasında uyğunsuzluq yoxdur."
            : $"{MismatchCount} sətirdə plan ilə fakt uyğun gəlmir — imzalamazdan əvvəl qeyd yazın.";

        ConfirmationText = sheet.IsConfirmed
            ? $"Təsdiqlənib: {ResolveName(sheet.ConfirmedBy)} · {sheet.ConfirmedAt?.ToLocalTime():dd.MM.yyyy HH:mm}"
            : "Təsdiqlənməyib";

        StatusMessage = sheet.Lines.Count == 0
            ? "Bu mağazada həmin gün üçün aktiv işçi tapılmadı."
            : string.Empty;
    }

    private string ResolveName(Guid? id) =>
        id is Guid g && _employeeNames.TryGetValue(g, out var n) ? n : "—";

    // ─────────────────────────── əməliyyatlar ───────────────────────────

    /// <summary>Seçilmiş sətrə menecer qeydi.</summary>
    [RelayCommand]
    private async Task AnnotateAsync()
    {
        if (SelectedLine is null || SelectedStore is null || !CanEdit) return;

        var note = ReasonInputWindow.Prompt(
            "Sətrə qeyd",
            $"{SelectedLine.EmployeeName} — bu günə aid izah (məsələn: «PIN cihazı işləmirdi, şifahi təsdiq»).",
            minLength: 0,
            hint: "Qeyd");
        if (note is null) return;

        await RunAsync(async () =>
        {
            var sheet = await _sheets.AnnotateAsync(
                _actor.CurrentScope, _actor.ActorId, SelectedStore.Id,
                DateOnly.FromDateTime(SelectedDate), SelectedLine.EmployeeId, note);
            Apply(sheet);
            StatusMessage = "Qeyd yazıldı.";
        });
    }

    /// <summary>Bütün tabelə aid ümumi qeyd.</summary>
    [RelayCommand]
    private async Task SaveManagerNoteAsync()
    {
        if (SelectedStore is null || !CanEdit) return;

        await RunAsync(async () =>
        {
            var sheet = await _sheets.SetManagerNoteAsync(
                _actor.CurrentScope, _actor.ActorId, SelectedStore.Id,
                DateOnly.FromDateTime(SelectedDate), ManagerNote);
            Apply(sheet);
            StatusMessage = "Ümumi qeyd yazıldı.";
        });
    }

    /// <summary>
    /// Tabeli imzalayır. Uyğunsuzluq varsa əvvəlcə xəbərdarlıq göstərilir — imza HR-a
    /// «hər şeyi gördüm və qəbul edirəm» siqnalı verir, ona görə sükutla keçmək olmaz.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (SelectedStore is null || !CanEdit) return;

        if (MismatchCount > 0)
        {
            var proceed = KompasDialog.Show(
                $"{MismatchCount} sətirdə plan ilə fakt uyğun gəlmir.\n\n" +
                "İmzaladıqdan sonra tabel yalnız İKİ ŞƏXS təsdiqi ilə geri açıla bilər.\n" +
                "Davam edilsin?",
                "Uyğunsuzluqlu tabel", System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (proceed != System.Windows.MessageBoxResult.Yes) return;
        }

        await RunAsync(async () =>
        {
            var sheet = await _sheets.ConfirmAsync(
                _actor.CurrentScope, _actor.ActorId, SelectedStore.Id,
                DateOnly.FromDateTime(SelectedDate));
            Apply(sheet);
            StatusMessage = "Tabel təsdiqləndi.";
        });
    }

    /// <summary>
    /// İmzanı geri alır — İKİ ŞƏXS + PIN + səbəb.
    /// <para>
    /// <b>PIN burada yoxlanılır, səlahiyyət isə use case-də.</b> Bölgü qəsdlidir: PIN
    /// ikinci şəxsin klaviaturanın önündə OLDUĞUNU sübut edir (bu, autentifikasiya
    /// məsələsidir və UI qatına aiddir); onun bu əməliyyata İCAZƏSİ olub-olmaması isə
    /// biznes qaydasıdır və ekranı yan keçən çağırışa da tətbiq olunmalıdır.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task ReopenAsync()
    {
        if (SelectedStore is null || !CanFill || !IsConfirmed) return;

        var candidates = _employeeNames
            .Where(kv => kv.Key != _actor.ActorId)
            .OrderBy(kv => kv.Value, StringComparer.CurrentCulture)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();

        if (candidates.Count == 0)
        {
            StatusMessage = "Təsdiqləyə biləcək ikinci şəxs tapılmadı.";
            return;
        }

        var result = DualControlWindow.Prompt(
            "Tabelin təsdiqini geri al",
            "Təsdiqlənmiş tabelin dəyişdirilməsi ikinci şəxsin iştirakını tələb edir. " +
            "Əməliyyat dəyişməz audit jurnalına yazılır.",
            "Səbəb",
            candidates,
            DailyAttendanceSheet.MinReopenReasonLength);
        if (result is null) return;

        await RunAsync(async () =>
        {
            // Y-04: bax `LeaveVerificationQueueViewModel`-dəki eyni çağırış — PIN yoxlaması
            // sessiyanın öz tenant-i ilə aparılır, sabit Root scope ilə YOX.
            var auth = await _pinAuth.AuthenticateAsync(
                _actor.CurrentScope, result.ApproverId, result.Pin, null);
            if (auth.Outcome != AuthOutcome.Success)
            {
                StatusMessage = auth.Outcome switch
                {
                    AuthOutcome.LockedOut =>
                        $"Təsdiqləyənin hesabı bloklanıb ({auth.LockoutRemaining?.TotalMinutes:F0} dəq).",
                    AuthOutcome.Deactivated => "Təsdiqləyən işçi aktiv deyil.",
                    AuthOutcome.TotpRequired or AuthOutcome.TotpInvalid =>
                        "Təsdiqləyən üçün əlavə doğrulama tələb olunur — bu ekrandan mümkün deyil.",
                    _ => "PIN yanlışdır — təsdiq alınmadı.",
                };
                return;
            }

            var sheet = await _sheets.ReopenAsync(
                _actor.CurrentScope, _actor.ActorId, result.ApproverId,
                SelectedStore.Id, DateOnly.FromDateTime(SelectedDate), result.Reason);
            Apply(sheet);
            StatusMessage = "Təsdiq geri alındı — tabel yenidən redaktə oluna bilər.";
        });
    }

    /// <summary>
    /// Ortaq icra qabığı. Use case-dən gələn <see cref="UnauthorizedAccessException"/> və
    /// <see cref="InvalidOperationException"/> mətnləri OLDUĞU KİMİ göstərilir — onlar
    /// istifadəçi üçün yazılmış Azərbaycan dilində izahlardır, texniki iz deyil.
    /// </summary>
    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            IsBusy = true;
            await action();
        }
        catch (UnauthorizedAccessException ex) { StatusMessage = ex.Message; }
        catch (InvalidOperationException ex) { StatusMessage = ex.Message; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Tabel əməliyyatı alınmadı");
            StatusMessage = UserFacingError.Describe(ex, "Əməliyyat alınmadı");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Statusun istifadəçi dilində qarşılığı.</summary>
    internal static string StatusTextAz(AutoAttendanceStatus status) => status switch
    {
        AutoAttendanceStatus.Verified => "Gəlib (təsdiqlənib)",
        AutoAttendanceStatus.Late => "Gecikib",
        AutoAttendanceStatus.Outside => "İcazədə (bayırda)",
        AutoAttendanceStatus.Absent => "Gəlməyib",
        AutoAttendanceStatus.OffDay => "İstirahət günü",
        AutoAttendanceStatus.Pending => "Təsdiq gözləyir",
        AutoAttendanceStatus.Unplanned => "Plansız işdə",
        AutoAttendanceStatus.AnnualLeave => "Məzuniyyətdə",
        _ => status.ToString(),
    };
}

public sealed record StoreOption(Guid Id, string NameAz)
{
    public override string ToString() => NameAz;
}

/// <summary>Tabelin bir ekran sətri — domen sətrinin göstərilməyə hazır surəti.</summary>
public sealed record SheetLineRow(
    Guid EmployeeId,
    string EmployeeName,
    string StatusText,
    bool PlannedOff,
    int LateMinutes,
    bool HasMismatch,
    string? ManagerNote)
{
    public string PlanText => PlannedOff ? "İstirahət" : "İş günü";
    public string LateText => LateMinutes > 0 ? $"{LateMinutes} dəq" : "—";
    public string NoteText => string.IsNullOrWhiteSpace(ManagerNote) ? "—" : ManagerNote!;
}
