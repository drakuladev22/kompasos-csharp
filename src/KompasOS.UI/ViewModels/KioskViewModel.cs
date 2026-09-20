using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 3 — İŞÇİ ANA EKRANI (Satıcı / Kamera Operatoru login-dən sonra bura düşür,
/// bax <c>LoginViewModel.RouteAfterLogin</c>). 5-vəziyyət dövrəsini göstərir və REAL
/// use case-lərə bağlıdır.
///
/// <para>
/// <b>K-15 — VƏZİFƏ AYRILIĞININ POZUNTUSU BAĞLANDI (SEC-001).</b> Bu ekranda «Kamera
/// təsdiqi → TƏSDİQ» adlı düymə var idi və o, <c>SimulateVerified</c> əmrini çağıraraq
/// işçinin ÖZ check-in-ini ÖZÜNÜN təsdiqləməsinə imkan verirdi: kamera operatoru tamamilə
/// yan keçilirdi və vəziyyət maşını mənasızlaşırdı. <b>Həmin düymə və əmr TAM SİLİNDİ</b> —
/// bu sinifdə artıq <see cref="WorkerEvent.CheckInVerified"/> və
/// <see cref="WorkerEvent.ReturnConfirmed"/> hadisələrini istifadəçi klikindən doğuran
/// HEÇ BİR yol yoxdur. Hər ikisi YALNIZ <see cref="LoadAsync"/>-in DB-dən oxuduğu
/// FAKTA görə tətbiq olunur, yəni təsdiqi başqa şəxs — kamera operatoru «Qayıdış Təsdiqi»
/// (<c>leave-verification</c>) ekranından — verir.
/// </para>
///
/// <para>
/// <b>Əvvəl ekran SKELETON idi:</b> heç bir use case/repo asılılığı yox idi, <c>StartCheckIn</c>
/// yalnız enum çevirirdi («bu skeleton məlumatı göstərir»), <c>EndShift</c> isə DB-yə heç nə
/// yazmırdı. İndi hər əməliyyat real portdan keçir:
/// <list type="bullet">
/// <item>«İşə başladım» → <see cref="AttendanceEventType.SessionStart"/> (davamiyyət jurnalı);</item>
/// <item>«İcazə istəyirəm» → <see cref="LeaveVerificationUseCase.OpenLeaveAsync"/> (STEP 1);</item>
/// <item>«Mən Qayıtdım» → <see cref="LeaveVerificationUseCase.ClaimReturnAsync"/> (STEP 2) —
/// sətir kamera operatorunun TƏSDİQ NÖVBƏSİNƏ düşür, STEP 3 ORADA verilir;</item>
/// <item>«Şifti sonlandır» → <see cref="AttendanceEventType.SessionEnd"/>.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>K-18 — «Cərimələrim» + etiraz.</b> İşçi öz nəşr olunmuş cərimələrini görür və 72 saatlıq
/// pəncərə açıq olduqda etiraz göndərə bilir (<see cref="FineAppealUseCase.SubmitAsync"/>).
/// Etiraz göndərilən kimi cərimə MÜBAHİSƏLİ olur və qərar verilənə qədər maaş hesabatına
/// DÜŞMÜR. Əvvəl bu yol ümumiyyətlə yox idi — cərimə 72-ci saatda avtomatik tutulurdu.
/// </para>
///
/// <para>
/// <b>Çökmə qapıları (<c>KioskShellViewModel</c> naxışı — POZULMAMALIDIR):</b> hər əməliyyat
/// <see cref="RunGuardedAsync"/>-dan keçir və heç bir istisna sızdırmır; davamiyyət yazısı
/// <see cref="TryLogAttendanceAsync"/> ilə yazılır — uğursuzluq axını dayandırmır, lakin
/// SÜKUTLA da udulmur, səbəb <see cref="StatusMessage"/>-də GÖRÜNÜR. UI kolleksiyaları
/// yalnız UI thread-ində (await davamlarında) dəyişdirilir.
/// </para>
/// </summary>
public partial class KioskViewModel : ObservableObject
{
    private readonly IAttendanceEventLogger _attendance;
    private readonly LeaveVerificationUseCase _leaves;
    private readonly ILeaveRequestRepository _leaveRepo;
    private readonly IFineRepository _fines;
    private readonly FineAppealUseCase _appeals;
    private readonly IEmployeeDirectory _employees;
    private readonly IConfigManager _config;
    private readonly ICurrentActorContext _actor;
    private readonly CatalogManagementUseCase _catalog;
    private readonly ILogger<KioskViewModel> _log;

    [ObservableProperty] private WorkerState _state = WorkerState.Available;
    [ObservableProperty] private string _employeeName = "İşçi hələ giriş etməyib";
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;

    /// <summary>Açıq icazənin qısa təsviri — «Çıxış 14:20 · İcazə 30 dəq».</summary>
    [ObservableProperty] private string? _openLeaveSummary;

    /// <summary>K-18 — işçiyə GÖRÜNƏN cərimələr (PENDING_REVIEW sətirlər gəlmir).</summary>
    public ObservableCollection<EmployeeFineRowViewModel> MyFines { get; } = new();

    /// <summary>Cərimə kartının öz səbəb sətri — kart boşdursa niyə boş olduğu yazılır.</summary>
    [ObservableProperty] private string? _finesStatus;

    /// <summary>
    /// Şift bu sessiyada başladılıbmı. <b>Niyə yaddaşdadır:</b> «şift açıqdır» faktını DB-dən
    /// oxuyan port hazırda YOXDUR (<c>IAttendanceRepository</c>-nin implementasiyası yoxdur) —
    /// UYDURMA oxu yazmaqdansa faktı olduğu kimi saxlayırıq. Proqram yenidən açılanda
    /// vəziyyət <see cref="WorkerState.Available"/>-dən başlayır və işçi «İşə başladım»-ı
    /// təkrar basır; davamiyyət jurnalı isə hər iki yazını saxlayır, yəni məlumat İTMİR.
    /// </summary>
    private bool _shiftStarted;

    /// <summary>Sonuncu yükləmədə açıq icazə VAR İDİMİ — qayıdışın təsdiqləndiyini
    /// (<see cref="WorkerEvent.ReturnConfirmed"/>) məhz bu fərq göstərir.</summary>
    private bool _hadOpenLeave;

    /// <summary>
    /// Test seam — prodda modal <see cref="ReasonInputWindow"/> açır (başlıq, mətn, minimum
    /// uzunluq → mətn və ya ləğvdə <c>null</c>). <c>KioskShellViewModel.ShowPinPrompt</c> ilə
    /// eyni naxış: WPF modalı pəncərəsiz mühitdə işləmir, ona görə YALNIZ dialoq nöqtəsi
    /// əvəzlənir — yoxlanan məntiq əsl kodda qalır.
    /// </summary>
    // Lambda, metod-qrupu YOX: `Prompt`-a `hint`/`multiline` seçimli parametrləri əlavə
    // olunandan sonra imza artıq bu delegat-a birbaşa uyğun gəlmir (CS0123).
    internal Func<string, string, int, string?> PromptText { get; set; } =
        (title, message, minLength) => ReasonInputWindow.Prompt(title, message, minLength);

    /// <summary>
    /// Test seam — İCAZƏ NÖVÜ seçimi (bax <see cref="PromptText"/>). Sərbəst mətn DEYİL,
    /// QAPALI siyahıdır: işçi yalnız HR_Admin-in kataloqa yazdığı sətirlərdən birini seçir,
    /// güzəşt müddətini isə server həmin sətirdən oxuyur.
    /// </summary>
    internal Func<string, string, IReadOnlyList<(Guid Key, string Label)>, Guid?> PickChoice { get; set; } =
        (title, message, options) => ChoiceInputWindow.Prompt(title, message, options);

    /// <summary>Test seam — şift bağlamanın geri qaytarılmayan təsdiqi (bax <see cref="PromptText"/>).</summary>
    internal Func<bool> ConfirmEndShift { get; set; } = () =>
        KompasDialog.Show(
            "Şifti sonlandırmaq istədiyinizə əminsiniz? Bu əməliyyat geri qaytarıla bilməz.",
            "Şifti sonlandır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public KioskViewModel(
        IAttendanceEventLogger attendance,
        LeaveVerificationUseCase leaves,
        ILeaveRequestRepository leaveRepo,
        IFineRepository fines,
        FineAppealUseCase appeals,
        IEmployeeDirectory employees,
        IConfigManager config,
        ICurrentActorContext actor,
        CatalogManagementUseCase catalog,
        ILogger<KioskViewModel> log)
    {
        _attendance = attendance;
        _leaves = leaves;
        _leaveRepo = leaveRepo;
        _fines = fines;
        _appeals = appeals;
        _employees = employees;
        _config = config;
        _actor = actor;
        _catalog = catalog;
        _log = log;
    }

    // ─────────────────────────── göstərim ───────────────────────────

    public string StateLabelAz => State switch
    {
        WorkerState.Available => "Mövcud — İşə başlaya bilərsiniz",
        WorkerState.CheckingIn => "Yoxlanılır — Kamera Operatoru gözlənilir",
        WorkerState.OnDuty => "🟢 Mağazada — Şift aktivdir",
        WorkerState.OnLeave => "🟡 İcazədə",
        WorkerState.Unavailable => "🔴 Əlçatan deyil",
        _ => "?"
    };

    public Brush StateBrush => State switch
    {
        WorkerState.Available => new SolidColorBrush(Color.FromRgb(0x3F, 0xBF, 0x6E)),  // success
        WorkerState.CheckingIn => new SolidColorBrush(Color.FromRgb(0xF0, 0xB4, 0x29)), // warning
        WorkerState.OnDuty => new SolidColorBrush(Color.FromRgb(0x2D, 0xD4, 0xBF)),     // mint
        WorkerState.OnLeave => new SolidColorBrush(Color.FromRgb(0x6B, 0xA6, 0xE8)),    // info
        WorkerState.Unavailable => new SolidColorBrush(Color.FromRgb(0xEF, 0x5A, 0x5A)), // danger
        _ => Brushes.Gray
    };

    /// <summary>Şift açıq deyil — «İşə başladım» yalnız burada mümkündür.</summary>
    public bool CanStartShift => State == WorkerState.Available;

    /// <summary>İcazə YALNIZ 🟢 Mağazada statusundan istənilir (domen qaydası ilə eyni).</summary>
    public bool CanRequestLeave => State == WorkerState.OnDuty;

    /// <summary>«Mən Qayıtdım» yalnız açıq icazə varkən və hələ təsdiq gözləmirkən.</summary>
    public bool CanClaimReturn => State == WorkerState.OnLeave && !IsAwaitingOperator;

    /// <summary>Şift açıqdırsa bağlana bilər (icazədə olan işçi əvvəlcə qayıtmalıdır).</summary>
    public bool CanEndShift => State is WorkerState.OnDuty or WorkerState.OnLeave;

    /// <summary>
    /// Qayıdış kamera operatorunun təsdiqini gözləyir. <b>Bu ekranda təsdiq düyməsi YOXDUR</b>
    /// (K-15) — sətir <c>leave-verification</c> növbəsindədir.
    /// </summary>
    [ObservableProperty] private bool _isAwaitingOperator;

    partial void OnStateChanged(WorkerState value)
    {
        OnPropertyChanged(nameof(StateLabelAz));
        OnPropertyChanged(nameof(StateBrush));
        RaiseGateChanged();
    }

    partial void OnIsAwaitingOperatorChanged(bool value) => RaiseGateChanged();

    private void RaiseGateChanged()
    {
        OnPropertyChanged(nameof(CanStartShift));
        OnPropertyChanged(nameof(CanRequestLeave));
        OnPropertyChanged(nameof(CanClaimReturn));
        OnPropertyChanged(nameof(CanEndShift));
    }

    // ─────────────────────────── yükləmə ───────────────────────────

    /// <summary>
    /// Vəziyyəti DB-dən yenidən çıxarır. <b>Vəziyyət maşınının «təsdiq» keçidləri YALNIZ
    /// BURADAN gəlir</b> — istifadəçi klikindən yox (K-15).
    /// </summary>
    public async Task LoadAsync()
    {
        await RunGuardedAsync(async () =>
        {
            StatusMessage = "Vəziyyət yoxlanılır…";

            var scope = _actor.CurrentScope;
            var employeeId = _actor.ActorId;

            await LoadEmployeeNameAsync(scope, employeeId);

            var open = await _leaveRepo.GetOpenForEmployeeAsync(scope.TenantId, employeeId);
            ApplyLeaveState(open);
            await LoadMyFinesAsync(scope, employeeId);

            StatusMessage = open is null
                ? (_shiftStarted ? "Şift aktivdir." : "Şiftə başlamağa hazırsınız.")
                : IsAwaitingOperator
                    ? "Qayıdışınız Kamera Operatorunun təsdiqini gözləyir. Təsdiqi siz verə bilməzsiniz."
                    : "İcazədəsiniz — qayıdanda «Mən Qayıtdım» düyməsini basın.";
        }, "KIOSK_LOAD");
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>
    /// Başlıqdakı adı REAL kataloqdan doldurur. Əvvəl ekran login-dən sonra da
    /// «İşçi hələ giriş etməyib» yazırdı — istifadəçi üçün bu, girişin alınmadığı
    /// təəssüratı yaradırdı. Ad tapılmasa mövcud mətn SAXLANILIR: uydurma ad yazmaqdansa
    /// dəyişməmiş qalması daha az zərərlidir.
    /// </summary>
    private async Task LoadEmployeeNameAsync(TenantScope scope, Guid employeeId)
    {
        try
        {
            var me = (await _employees.ListActiveAsync(scope))
                .FirstOrDefault(e => e.Id == employeeId);
            if (me is not null) EmployeeName = me.FullName;
        }
        catch (Exception ex)
        {
            // Kataloq oxunmadı — ekran BAĞLANMIR, yalnız ad köhnə qalır (log-a düşür).
            _log.LogWarning(ex, "KIOSK_EMPLOYEE_NAME_UNAVAILABLE emp={Emp}", employeeId);
        }
    }

    /// <summary>
    /// Açıq icazə sətrinə görə vəziyyəti hesablayır.
    /// <para>
    /// <b>🟡 və ⚠️ sətir <see cref="WorkerState.OnLeave"/> QALIR</b> — «Qayıtdım» demək
    /// qayıtmaq DEYİL: vəziyyət maşınında <see cref="WorkerState.OnDuty"/>-yə keçid
    /// <see cref="WorkerEvent.ReturnConfirmed"/> tələb edir və onu yalnız kamera operatoru
    /// verir. Ayrıca <see cref="IsAwaitingOperator"/> bayrağı istifadəçiyə nə gözlədiyini
    /// izah edir.
    /// </para>
    /// </summary>
    private void ApplyLeaveState(KompasOS.Core.Domain.Leaves.LeaveRequest? open)
    {
        if (open is null)
        {
            IsAwaitingOperator = false;
            OpenLeaveSummary = null;

            // Açıq icazə İTDİ → kamera operatoru qayıdışı TƏSDİQLƏDİ. Keçidi burada tətbiq
            // edirik, çünki fakt DB-dəndir; istifadəçi kliki bu keçidi doğura bilmir.
            if (_hadOpenLeave && WorkerStateMachine.TryTransition(
                    State, WorkerEvent.ReturnConfirmed, out var confirmed))
            {
                State = confirmed;
                StatusMessage = "Qayıdışınız Kamera Operatoru tərəfindən təsdiqləndi.";
            }
            else if (State is not WorkerState.OnDuty)
            {
                State = _shiftStarted ? WorkerState.OnDuty : WorkerState.Available;
            }

            _hadOpenLeave = false;
            return;
        }

        _hadOpenLeave = true;
        _shiftStarted = true;   // açıq icazə şiftin açıq olduğunu sübut edir
        State = WorkerState.OnLeave;
        IsAwaitingOperator = open.Status is LeaveStatus.PendingReturnVerification
                                          or LeaveStatus.TimeoutEscalated;
        OpenLeaveSummary =
            $"Çıxış {open.RequestedTime.ToLocalTime():HH:mm} · İcazə {open.AllowanceMinutes} dəq" +
            (open.ReturnClaimedTime is DateTimeOffset t
                ? $" · «Qayıtdım» {t.ToLocalTime():HH:mm}"
                : string.Empty);
    }

    // ─────────────────────────── əməliyyatlar ───────────────────────────

    /// <summary>
    /// «İşə başladım» — GƏLİŞ SİQNALI. Davamiyyət jurnalına real sətir yazır.
    /// <para>
    /// <b>Bu, təsdiq DEYİL:</b> vəziyyət <see cref="WorkerState.CheckingIn"/>-ə keçir və
    /// ORADA QALIR. <see cref="WorkerState.OnDuty"/>-yə keçid üçün lazım olan
    /// <see cref="WorkerEvent.CheckInVerified"/> bu sinifdə HEÇ BİR düymədən doğmur (K-15) —
    /// yazı uğurlu olduqda şift açıq sayılır və işçi icazə istəyə bilir, lakin bunu
    /// «özünü təsdiqləmə» edən əmr YOXDUR: keçidi <see cref="MarkShiftOpen"/> DB yazısının
    /// FAKTINA görə tətbiq edir, istifadəçinin qərarına görə yox.
    /// </para>
    /// </summary>
    [RelayCommand]
    private Task StartShiftAsync() => RunGuardedAsync(async () =>
    {
        if (!CanStartShift)
        {
            StatusMessage = "Şift artıq açıqdır.";
            return;
        }

        if (!WorkerStateMachine.TryTransition(State, WorkerEvent.CheckInStarted, out var next))
        {
            StatusMessage = "Cari vəziyyətdən işə başlamaq mümkün deyil.";
            return;
        }
        State = next;

        var notice = await LogAttendanceAsync(AttendanceEventType.SessionStart);
        if (notice is not null)
        {
            // Yazı düşdü — UYDURMA «şift açıldı» GÖSTƏRMİRİK. Vəziyyət `CheckingIn`-də
            // qalır və səbəb ekranda görünür (fail-loud).
            StatusMessage = "Gəlişiniz qeydə alınmadı: " + notice + " — rəhbərə bildirin.";
            return;
        }

        MarkShiftOpen();
        StatusMessage = "Gəlişiniz qeydə alındı. İş gününüz uğurlu olsun.";
    }, "KIOSK_SHIFT_START");

    /// <summary>
    /// Davamiyyət yazısı UĞURLU olduqda şifti açıq sayır. Keçidi FAKT doğurur (DB sətri),
    /// istifadəçi kliki yox — K-15-in bağladığı naxış məhz bunun əksi idi.
    /// </summary>
    private void MarkShiftOpen()
    {
        _shiftStarted = true;
        if (WorkerStateMachine.TryTransition(State, WorkerEvent.CheckInVerified, out var onDuty))
            State = onDuty;
    }

    /// <summary>
    /// Kvota xəbərdarlığının işçiyə görünən mətni. Boş sətir = xəbərdarlıq yoxdur.
    /// <para>
    /// SPEC (10843 / 10908 / 11530): gündəlik fasilə sayı və aylıq icazə həddi
    /// <b>BLOKLAMIR</b> — aşılanda yalnız xəbərdarlıq göstərilir və axın davam edir.
    /// </para>
    /// </summary>
    /// <summary>
    /// Bloklayan soyuma qaydasının işçiyə görünən adı. <c>None</c> növ deyil — ümumi
    /// qaydadır (bütün icazələr arasındakı döşəmə), ona görə burada
    /// <c>BreakKindExtensions.LabelAz</c> işlədilmir: o, <c>None</c> üçün sadəcə «İcazə»
    /// verir və işçi hansı qaydanın işlədiyini ayırd edə bilməzdi.
    /// </summary>
    private static string CooldownRuleLabel(KompasOS.Core.Domain.Leaves.BreakKind rule) => rule switch
    {
        KompasOS.Core.Domain.Leaves.BreakKind.Lunch => "İki nahar fasiləsi arasında",
        KompasOS.Core.Domain.Leaves.BreakKind.Tea => "İki çay fasiləsi arasında",
        _ => "İki icazə arasında",
    };

    private static string QuotaWarningSuffix(LeaveQuotaWarning warning) => warning switch
    {
        LeaveQuotaWarning.BreakLimitExceeded =>
            "\n\n⚠️ Bu gün üçün fasilə sayı həddi aşıldı — icazə açıldı, lakin rəhbərinizə bildirilir.",
        LeaveQuotaWarning.MonthlyLimitExceeded =>
            "\n\n⚠️ Aylıq icazə həddiniz aşıldı — icazə açıldı, lakin rəhbərinizə bildirilir.",
        _ => string.Empty,
    };

    /// <summary>STEP 1 — «İcazə İstəyirəm». Gecikmə cəriməsinin başladığı yer.</summary>
    [RelayCommand]
    private Task RequestLeaveAsync() => RunGuardedAsync(async () =>
    {
        if (!CanRequestLeave)
        {
            StatusMessage = "İcazə yalnız şift açıq olanda istənilə bilər.";
            return;
        }

        if (_actor.CurrentStoreScope.StoreIds.Count != 1)
        {
            // Mağaza MƏCBURİDİR: cərimə hansı mağazaya yazılacağını bilməlidir.
            // `Guid.Empty` ilə yazmaq cəriməni sahibsiz qoyardı.
            StatusMessage =
                "Hesabınıza mağaza təyin edilməyib — icazə sorğusu yaradıla bilmir. HR ilə əlaqə saxlayın.";
            return;
        }
        var storeId = _actor.CurrentStoreScope.StoreIds.First();

        // ANTİ-FRAUD: burada aktor işçinin ÖZÜDÜR. Əvvəl bu ekran «Neçə dəqiqəlik icazə
        // istəyirsiniz?» deyə SƏRBƏST rəqəm soruşurdu və həmin rəqəm birbaşa güzəşt kimi
        // işlənirdi — yəni işçi cərimə düsturunun («max(0, gecikmə) × 2 + istənilən»)
        // «istənilən» hissəsini ÖZÜ təyin edirdi. İndi yalnız KATALOQ sətri seçilir;
        // müddəti server həmin sətirdən oxuyur (LeaveVerificationUseCase.OpenLeaveAsync).
        IReadOnlyList<KompasOS.Core.Domain.Catalog.LeaveTypeCatalogItem> types;
        try
        {
            types = await _catalog.ListLeaveTypesForSelectionAsync(_actor.CurrentScope.TenantId);
        }
        catch (Exception ex)
        {
            // Fail-loud: kataloq oxunmadıqda UYDURMA güzəştlə icazə açmırıq — səbəb görünür.
            _log.LogWarning(ex, "KIOSK_LEAVE_TYPES_UNAVAILABLE tenant={Tenant}", _actor.CurrentScope.TenantId);
            StatusMessage = "İcazə növləri oxunmadı — icazə açıla bilmir. Rəhbərinizə bildirin.";
            return;
        }

        if (types.Count == 0)
        {
            StatusMessage =
                "İcazə növü kataloqu boşdur — HR_Admin ən azı bir növ əlavə etməlidir. İcazə açılmadı.";
            return;
        }

        var chosen = PickChoice(
            "İcazə növü",
            "İcazənin növünü seçin — müddət növün kataloq sətrindən götürülür.\n\n" +
            "Gecikməniz bu güzəştdən artıq olarsa cərimə hesablanır — cərimə operatorun " +
            "klik anına görə YOX, təsdiqlənmiş faktiki qayıdış vaxtına görə hesablanır.",
            types.Select(t => ((Guid)t.Id, $"{t.Name} — {t.DefaultDurationMinutes} dəq")).ToList());
        if (chosen is not Guid leaveTypeId) return;

        var result = await _leaves.OpenLeaveAsync(
            _actor.CurrentScope.TenantId, _actor.ActorId, storeId,
            employeeIsInStore: true,
            leaveTypeId: leaveTypeId);

        StatusMessage = result.Outcome switch
        {
            // Hədd aşılması icazəni BLOKLAMIR (SPEC) — sətir yaradılır, xəbərdarlıq isə
            // GÖRÜNÜR: sükutla buraxsaydıq, işçi rəhbərinə bildirildiyindən xəbərsiz qalardı.
            LeaveVerificationOutcome.Ok => "İcazəniz açıldı. Qayıdanda «Mən Qayıtdım» düyməsini basın."
                + QuotaWarningSuffix(result.Warning),
            LeaveVerificationOutcome.AlreadyOpen => "Əvvəlki icazəniz hələ açıqdır.",
            // Soyuma qapısı. Həm qalan dəqiqə, həm BLOKLAYAN QAYDA yazılır: hər növün
            // öz soyuması var, ona görə «niyə naharı gözləyirəm, axı çaydan qayıtmışam?»
            // sualı yalnız qaydanın adı göstəriləndə cavablanır.
            LeaveVerificationOutcome.CooldownActive =>
                $"{CooldownRuleLabel(result.CooldownRule)}: {result.CooldownRemainingMinutes} dəqiqə "
                + "gözləmək lazımdır — sonuncu qayıdışınızdan bəri müddət dolmayıb.",
            LeaveVerificationOutcome.NotInStore => "Sistem sizi mağazada görmür — icazə açılmadı.",
            LeaveVerificationOutcome.UntrustedClock =>
                "Server saatı təsdiqlənməyib — icazə açılmadı, çünki gecikmə hesablana bilməz.",
            _ => $"İcazə açılmadı ({result.Outcome}).",
        };

        // Davamiyyət jurnalı ayrıca saxlanılır: icazə sorğusu təsdiq/cərimə axınıdır,
        // hadisə jurnalı isə xam «kim nə vaxt çıxdı» qeydidir. İkisi fərqli məqsədə xidmət edir.
        if (result.Outcome == LeaveVerificationOutcome.Ok)
        {
            var notice = await LogAttendanceAsync(AttendanceEventType.BreakStart);
            if (notice is not null) StatusMessage += " (Davamiyyət jurnalı yazılmadı: " + notice + ")";
        }

        await LoadAsync();
    }, "KIOSK_LEAVE_OPEN");

    /// <summary>
    /// STEP 2 — «Mən Qayıtdım». <b>Axın BURADA BİTİR:</b> sətir kamera operatorunun təsdiq
    /// növbəsinə düşür (🟡) və STEP 3 orada verilir. İşçi öz qayıdışını təsdiqləyə bilməz.
    /// </summary>
    [RelayCommand]
    private Task ClaimReturnAsync() => RunGuardedAsync(async () =>
    {
        if (!CanClaimReturn)
        {
            StatusMessage = IsAwaitingOperator
                ? "Qayıdışınız artıq bildirilib — Kamera Operatorunun təsdiqi gözlənilir."
                : "Açıq icazəniz yoxdur.";
            return;
        }

        var result = await _leaves.ClaimReturnAsync(_actor.CurrentScope.TenantId, _actor.ActorId);

        StatusMessage = result.Outcome switch
        {
            LeaveVerificationOutcome.Ok =>
                "Qayıdışınız qeydə alındı. Kamera Operatoru təsdiqləyənə qədər gözləyin — " +
                "təsdiqi siz verə bilməzsiniz.",
            LeaveVerificationOutcome.NotFound => "Açıq icazə tapılmadı — siyahını yeniləyin.",
            LeaveVerificationOutcome.UntrustedClock =>
                "Server saatı təsdiqlənməyib — qayıdış möhürlənmədi. Bir azdan təkrar cəhd edin.",
            LeaveVerificationOutcome.InvalidState => "Bu icazə artıq qayıdış mərhələsindədir.",
            _ => $"Qayıdış qeydə alınmadı ({result.Outcome}).",
        };

        if (result.Outcome == LeaveVerificationOutcome.Ok)
        {
            var notice = await LogAttendanceAsync(AttendanceEventType.BreakEnd);
            if (notice is not null) StatusMessage += " (Davamiyyət jurnalı yazılmadı: " + notice + ")";
        }

        await LoadAsync();
    }, "KIOSK_LEAVE_CLAIM");

    /// <summary>Şifti bağlayır — davamiyyət jurnalına <c>SESSION_END</c> yazılır.</summary>
    [RelayCommand]
    private Task EndShiftAsync() => RunGuardedAsync(async () =>
    {
        if (!CanEndShift)
        {
            StatusMessage = "Açıq şift yoxdur.";
            return;
        }

        if (IsAwaitingOperator)
        {
            StatusMessage =
                "Qayıdışınız hələ təsdiqlənməyib — şifti bağlamazdan əvvəl Kamera Operatoruna bildirin.";
            return;
        }

        // Kritik əməliyyat: şift bağlamaq geri qaytarıla bilməz — istifadəçidən təsdiq alınır.
        if (!ConfirmEndShift()) return;

        var notice = await LogAttendanceAsync(AttendanceEventType.SessionEnd);

        // Şift HƏR HALDA bağlanır: yarımçıq vəziyyətdə saxlamaq işçini terminalda kilidləyərdi.
        // Yazılmayan hadisə sükutla itmir — səbəb ekranda qalır.
        if (WorkerStateMachine.TryTransition(State, WorkerEvent.ShiftEnded, out var next))
            State = next;
        _shiftStarted = false;
        _hadOpenLeave = false;
        IsAwaitingOperator = false;
        OpenLeaveSummary = null;

        StatusMessage = notice is null
            ? "Şift bağlandı. Sabaha qədər!"
            : "Şift bağlandı, LAKİN qeydə alınmadı: " + notice + " — rəhbərə bildirin.";
    }, "KIOSK_SHIFT_END");

    // ═════════════════════ K-18 — «Cərimələrim» və etiraz ═════════════════════

    /// <summary>
    /// İşçiyə GÖRÜNƏN cərimələr. <c>PENDING_REVIEW</c> sətirlər port tərəfindən onsuz da
    /// süzülür (<see cref="Fine.IsVisibleToEmployee"/>) — mövcud olmayan cərimə göstərmək
    /// bu ekranda edilə biləcək ən ağır səhvdir.
    /// </summary>
    private async Task LoadMyFinesAsync(TenantScope scope, Guid employeeId)
    {
        MyFines.Clear();
        try
        {
            var list = await _fines.ListVisibleForEmployeeAsync(scope, employeeId);
            var now = DateTimeOffset.UtcNow;
            foreach (var f in list.OrderByDescending(f => f.PublishedAt ?? f.IssuedAt))
                MyFines.Add(new EmployeeFineRowViewModel(f, now));

            FinesStatus = MyFines.Count == 0
                ? "Cəriməniz yoxdur."
                : $"{MyFines.Count} cərimə. Etiraz pəncərəsi açıq olanlara «Etiraz et» düyməsi görünür.";
        }
        catch (NotSupportedException ex)
        {
            // Port implement edilməyib — BOŞ SİYAHI «cəriməniz yoxdur» demək olardı və işçi
            // etiraz müddətini bilmədən itirərdi. Səbəb GÖRÜNÜR.
            _log.LogError(ex, "KIOSK_FINES_PORT_MISSING emp={Emp}", employeeId);
            FinesStatus = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_FINES_LOAD_FAILED emp={Emp}", employeeId);
            FinesStatus = UserFacingError.Describe(ex, "Cərimələr yüklənmədi");
        }
    }

    /// <summary>
    /// K-18 — işçi öz cəriməsinə etiraz göndərir. Səlahiyyət/pəncərə/sahiblik yoxlamaları
    /// UI-da DEYİL, <see cref="FineAppealUseCase.SubmitAsync"/>-dədir; burada yalnız düymənin
    /// görünüşü və mətnlər idarə olunur.
    /// </summary>
    [RelayCommand]
    private Task AppealFineAsync(EmployeeFineRowViewModel? row) => RunGuardedAsync(async () =>
    {
        if (row is null) return;
        if (!row.CanAppeal)
        {
            StatusMessage = row.AppealBlockedReason;
            return;
        }

        var reason = PromptText(
            "Cəriməyə etiraz",
            $"{row.SourceText} — {row.AmountText}\n\n" +
            $"Etirazınızın səbəbini yazın (minimum {FineAppeal.MinAppealReasonLength} simvol). " +
            "Etiraz HR-a göndərilir; qərar verilənə qədər bu cərimə maaşınızdan TUTULMUR:",
            FineAppeal.MinAppealReasonLength);
        if (reason is null) return;

        try
        {
            var submission = await _appeals.SubmitAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, _actor.ActorId,
                row.FineId, reason);

            StatusMessage =
                $"Etirazınız göndərildi ({submission.Appeal.Id.ToString()[..8]}). " +
                "HR qərar verənə qədər cərimə maaş hesabatına düşməyəcək.";
            await LoadAsync();
        }
        catch (UnauthorizedAccessException ex) { StatusMessage = ex.Message; }
        catch (InvalidOperationException ex) { StatusMessage = ex.Message; }
    }, "KIOSK_FINE_APPEAL");

    // ─────────────────────────── çökmə qapıları ───────────────────────────

    /// <summary>
    /// Bütün əmrlərin YEGANƏ giriş nöqtəsi. <c>KioskShellViewModel.RunGuarded</c> ilə eyni
    /// müqavilə: heç bir istisna sızmır (tutulmamış istisna <c>App.xaml.cs</c>-ə çıxıb prosesi
    /// öldürür), səbəb isə ekranda GÖRÜNƏN mətnə çevrilir — sükutla udulmur.
    /// </summary>
    private async Task RunGuardedAsync(Func<Task> operation, string tag)
    {
        try
        {
            IsBusy = true;
            await operation();
        }
        catch (UnauthorizedAccessException ex) { StatusMessage = ex.Message; }
        catch (InvalidOperationException ex) { StatusMessage = ex.Message; }
        catch (Exception ex)
        {
            _log.LogCritical(ex, "KIOSK_MAIN_UNHANDLED {Tag} — ekran çökmədən davam edir", tag);
            StatusMessage = UserFacingError.Describe(ex, "Sistem xətası baş verdi — rəhbərə bildirin");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Davamiyyət hadisəsini yazır. <c>null</c> = uğur; əks halda istifadəçiyə göstəriləcək
    /// səbəb (<c>KioskShellViewModel.TryLogAttendanceAsync</c> ilə eyni müqavilə).
    /// </summary>
    private async Task<string?> LogAttendanceAsync(AttendanceEventType type)
    {
        try
        {
            string? deviceUuid = null;
            try { deviceUuid = (await _config.LoadAsync())?.DeviceUuid; }
            catch (Exception ex)
            {
                // Cihaz UUID-i olmadan da yazırıq — hadisənin özü UUID-dən vacibdir.
                _log.LogWarning(ex, "KIOSK_CONFIG_LOAD_FAILED — davamiyyət cihazsız yazılır");
            }

            await _attendance.LogAsync(new AttendanceEvent(
                _actor.CurrentScope.TenantId,
                _actor.ActorId,
                _actor.CurrentStoreScope.StoreIds.Count == 1
                    ? _actor.CurrentStoreScope.StoreIds.First()
                    : null,
                type,
                DateTimeOffset.UtcNow,
                DeviceUuid: deviceUuid));
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_ATTENDANCE_LOG_FAILED {Type} emp={Emp}", type, _actor.ActorId);
            return UserFacingError.Describe(ex);
        }
    }
}

/// <summary>
/// K-18 — işçinin öz cərimə sətri. Yalnız GÖSTƏRMƏ + «etiraz mümkündürmü» sualı;
/// qərarların hamısı use case-dədir.
/// </summary>
public sealed class EmployeeFineRowViewModel
{
    public EmployeeFineRowViewModel(Fine fine, DateTimeOffset now)
    {
        _fine = fine;
        _now = now;
    }

    private readonly Fine _fine;
    private readonly DateTimeOffset _now;

    public Guid FineId => _fine.Id;

    /// <summary>Cari məbləğ — azaldılmış cərimə AZALDILMIŞ rəqəmi göstərməlidir.</summary>
    public string AmountText => _fine.Amount.ToString();

    public string SourceText => _fine.Source switch
    {
        FineSource.AutoDelay => "İcazədən gecikmə",
        FineSource.AutoLateArrival => "İşə gecikmə",
        FineSource.ManualCamera => "Kamera qeydi",
        _ => _fine.Source.ToString(),
    };

    public string IssuedText => (_fine.PublishedAt ?? _fine.IssuedAt).ToLocalTime().ToString("dd.MM.yyyy HH:mm");

    public string StatusAz => _fine.Status switch
    {
        FineStatus.Published => _fine.HasOpenAppeal ? "Etiraz baxılır" : "Qüvvədədir",
        FineStatus.Reversed => "Ləğv edilib",
        FineStatus.Reduced => "Azaldılıb",
        FineStatus.PendingReview => "İcmalda",
        _ => _fine.Status.ToString(),
    };

    /// <summary>Etiraz pəncərəsinin bitməsinə qalan vaxt — işçinin ilk itirəcəyi hüquq.</summary>
    public string AppealDeadlineText
    {
        get
        {
            if (_fine.AppealWindowClosesAt is not DateTimeOffset closes) return "—";
            if (closes <= _now) return "Müddət bitib";
            var hours = (closes - _now).TotalHours;
            // Yuxarı yuvarlaqlaşdırma: 40 dəqiqə qalıbsa «0 saat» yazmaq müddətin bitdiyi
            // təəssüratı yaradar və işçi etirazdan imtina edərdi.
            return $"{Math.Ceiling(hours):F0} saat qalıb";
        }
    }

    /// <summary>
    /// Etiraz düyməsi göstərilsinmi. <b>Bu, səlahiyyət qapısı DEYİL</b> — həqiqi qapı
    /// <see cref="FineAppealUseCase.SubmitAsync"/>-dədir (sahiblik + pəncərə + təkrar).
    /// Burada yalnız işləməyəcək düyməni göstərməmək məqsədi var.
    /// </summary>
    public bool CanAppeal =>
        _fine.Status is FineStatus.Published
        && !_fine.HasOpenAppeal
        && _fine.IsAppealWindowOpen(_now);

    /// <summary>Düymə gizlidirsə səbəb — «düymə yoxdur» sükutu işçini HR-a göndərərdi.</summary>
    public string AppealBlockedReason =>
        _fine.HasOpenAppeal ? "Bu cəriməyə etirazınız artıq baxılır."
        : _fine.Status is FineStatus.Reversed or FineStatus.Reduced
            ? "Bu cərimə artıq ləğv/azaldılıb — etiraza ehtiyac yoxdur."
        : !_fine.IsAppealWindowOpen(_now) ? "Etiraz müddəti bitib."
        : "Bu cəriməyə etiraz göndərilə bilməz.";
}
