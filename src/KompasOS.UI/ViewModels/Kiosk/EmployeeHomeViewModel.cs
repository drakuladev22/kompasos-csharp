using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Rewards;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels.Kiosk;

/// <summary>
/// Python `EmployeeHomeScreen` VM ekvivalenti (group_a_kiosk.py). Kiosk PIN pad-də
/// uğurlu giriş sonrası göstərilir. 8 kart Python-a uyğun:
/// tasks / points / fines / annual_leave / transfer / handoff / open_shifts / announcements.
///
/// <para>
/// <b>UYDURMA DATA QADAĞANDIR.</b> Bu VM heç bir kart üçün defolt rəqəm QURMUR: yüklənməmiş
/// kart sıfır/boş qalır və yanında SƏBƏB göstərilir (<c>…Status</c> sahələri). Səbəb: əvvəlki
/// versiya hər işçiyə eyni saxta «1 cərimə · 25 ₼» göstərirdi — mövcud olmayan cərimə
/// göstərmək bu ekranda edilə biləcək ən ağır səhvdir (işçi etiraz müddətini itirdiyini
/// düşünür, HR-a müraciət edir, güvən itir).
/// </para>
/// <para>
/// <b>Kartlar bir-birindən ASILI DEYİL:</b> hər kartın öz <c>…Status</c> sahəsi var və
/// <see cref="KompasOS.UI.Services.Kiosk.EmployeeHomeDataLoader"/> hər birini ayrıca
/// try/catch ilə yükləyir — birinin xətası qalan yeddisini boş qoymur.
/// </para>
/// </summary>
public partial class EmployeeHomeViewModel : ObservableObject
{
    [ObservableProperty] private string _employeeName = "—";
    [ObservableProperty] private string _positionName = "—";
    [ObservableProperty] private string _storeName = "—";
    [ObservableProperty] private string _dateLabel = "";

    // ============ 1) Tapşırıqlar ============
    public ObservableCollection<TaskRow> Tasks { get; } = new();
    /// <summary>Boş sətir = kart düzgün yükləndi. Doludursa səbəb kartda göstərilir.</summary>
    [ObservableProperty] private string _tasksStatus = "";

    // ============ 2) Xallar ============

    /// <summary>
    /// «Xallar» kartı görünsünmü — yalnız satış edənlərdə (Satıcı, Mağaza meneceri).
    /// Loader kontekstdən qoyur (<c>KioskHomeContext.EarnsSalesPoints</c>). Defolt
    /// <c>false</c>: kontekst gəlməmiş kart görünüb sonra yox olmasın.
    /// </summary>
    [ObservableProperty] private bool _showPointsCard;

    [ObservableProperty] private int _pointsTotal;
    [ObservableProperty] private int _monthlyDelta;
    [ObservableProperty] private int _toNextReward;
    [ObservableProperty] private string _pointsStatus = "";

    /// <summary>
    /// K-17 — «bu xallar haradan gəldi?» sualının cavabı. Kart yalnız ÜÇ rəqəm göstərirdi;
    /// işçi sətirləri görə bilmirdi.
    /// <para>
    /// Ayrı pəncərə AÇILMIR: kiosk toxunuş ekranıdır və modal pəncərə tam ekran kiosk
    /// çərçivəsindən çıxa bilər. Detal elə kartın içində açılır.
    /// </para>
    /// </summary>
    public ObservableCollection<KompasOS.UI.Services.Kiosk.PointsDetailRow> PointsDetail { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPointsDetail))]
    private bool _isPointsDetailOpen;

    public bool HasPointsDetail => IsPointsDetailOpen && PointsDetail.Count > 0;

    /// <summary>
    /// Hədiyyə bölməsi (sahibin təsviri 2026-09-28: «proqram üzərindən hədiyyələri götürmək
    /// olsun; satıcıya sadəcə gözləyir düşsün, göndərilibsə göndərildi»). Detal kimi kartın
    /// İÇİNDƏ açılır — ayrıca ekran satıcını kabinetdən çıxarardı.
    /// </summary>
    public ObservableCollection<RewardOfferRow> RewardOffers { get; } = new();

    /// <summary>İşçinin öz sorğuları və vəziyyətləri — ən yenisi əvvəl.</summary>
    public ObservableCollection<RewardRequestRow> RewardRequests { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRewardOffers), nameof(HasRewardRequests))]
    private bool _isRewardsOpen;

    /// <summary>Hədiyyə bölməsinin öz mesajı («kataloq boşdur», «xal çatmır»).</summary>
    [ObservableProperty] private string _rewardsStatus = "";

    public bool HasRewardOffers => IsRewardsOpen && RewardOffers.Count > 0;
    public bool HasRewardRequests => IsRewardsOpen && RewardRequests.Count > 0;

    // ============ 3) Cərimələr ============
    [ObservableProperty] private int _finesCount;
    [ObservableProperty] private string _finesTotalText = "0 ₼";
    [ObservableProperty] private string? _latestFineNote;
    [ObservableProperty] private int _appealDaysLeft;
    [ObservableProperty] private string _finesStatus = "";

    /// <summary>
    /// «Etiraz üçün N gün qalıb» sətrinin görünməsi. Ayrıca bayraq lazımdır, çünki
    /// <see cref="AppealDaysLeft"/> = 0 İKİ fərqli hal deməkdir: «pəncərə bağlanıb» və
    /// «heç bir cərimə yoxdur». İkinci halda sayğacı göstərmək işçiyə mövcud olmayan
    /// bir müddətin bitdiyini deyərdi.
    /// </summary>
    [ObservableProperty] private bool _hasAppealCountdown;

    // ============ 4) İllik məzuniyyət balansı ============
    [ObservableProperty] private int _annualLeaveDaysTotal;
    [ObservableProperty] private int _annualLeaveDaysUsed;
    [ObservableProperty] private int _annualLeaveDaysAvailable;
    [ObservableProperty] private string _annualLeaveStatus = "";

    /// <summary>
    /// HR təsdiqini gözləyən sorğu («Gözləyən sorğu: 02.11 – 03.11»). Canlı QA (2026-09-28):
    /// sorğu göndərildikdən sonra kartda heç nə dəyişmirdi — işçi sorğunun getdiyini bilmir və
    /// təkrar göndərirdi (dublikat qoruyucusu məhz bunu tutdu). Boş = gözləyən sorğu yoxdur.
    /// </summary>
    [ObservableProperty] private string _annualLeavePendingText = "";

    // ============ 5) Filial köçürmə sorğusu ============
    [ObservableProperty] private string? _transferRequestStatus;
    [ObservableProperty] private string _transferStatus = "";

    /// <summary>
    /// Açıq köçürmə sorğusunun kimliyi — geri götürmə əmri üçün.
    /// <para>
    /// K-17: kart yalnız «Baxılır» mətnini göstərirdi və işçi öz sorğusundan əl çəkə
    /// bilmirdi. Geri götürmə «kiməsə qərar vermək» deyil, öz tələbini ləğv etməkdir.
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenTransferRequest))]
    private Guid? _transferRequestId;

    public bool HasOpenTransferRequest => TransferRequestId is not null;

    // ============ 6) Növbə təhvili qeydləri ============
    public ObservableCollection<HandoffNote> HandoffNotes { get; } = new();
    [ObservableProperty] private string _handoffStatus = "";

    // ============ 7) Açıq növbələr ============
    public ObservableCollection<OpenShift> OpenShifts { get; } = new();
    [ObservableProperty] private string _openShiftsStatus = "";

    // ============ 8) Elanlar ============
    public ObservableCollection<Announcement> Announcements { get; } = new();
    [ObservableProperty] private string _announcementsStatus = "";

    /// <summary>
    /// «Yaxınlaşan günlər» — ad günləri. Elanların ALTINDA, eyni kartda göstərilir
    /// (istifadəçi tələbi: «kimin ad günü, özəl günlər varsa aşağıda görünməlidir»).
    /// <para>
    /// <b>Ayrıca icazə YOXDUR:</b> bunu bütün işçilər görür. Göstərilən yeganə məlumat AD
    /// və QEYD GÜNÜDÜR — yaş/doğum ili GÖSTƏRİLMİR (həssas sahə; port onu onsuz da
    /// qaytarmır, bax <c>IBirthdayDirectory</c>).
    /// </para>
    /// </summary>
    public ObservableCollection<UpcomingDay> UpcomingDays { get; } = new();
    [ObservableProperty] private string _upcomingDaysStatus = "";

    /// <summary>Fasiləyə çıxış — BreakStart event, lock overlay.</summary>
    /// <summary>
    /// Kart altlığındakı «Fasiləyə çıx» düyməsi görünsünmü.
    ///
    /// <para>
    /// <b>Kiosk terminalında <c>true</c>:</b> orada bu altlıq yeganə idarə zolağıdır.
    /// <b>Şəxsi kabinetdə <c>false</c>:</b> ekranın öz yuxarı zolağında eyni düymə var və
    /// ikisi yanaşı görünürdü — bir səhifədə eyni əməliyyatın iki düyməsi istifadəçini
    /// «bunlar fərqlidirmi?» sualı ilə qarşılayır.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _showBreakInFooter = true;

    /// <summary>
    /// Kart altlığındakı «Çıxış» düyməsi görünsünmü.
    ///
    /// <para>
    /// <b>Kiosk terminalında <c>true</c>:</b> orada yan menyu YOXDUR, yəni bu düymə
    /// PIN ekranına qayıtmağın yeganə yoludur.
    /// <b>Şəxsi kabinetdə <c>false</c>:</b> sistemdən çıxış yan menyunun altındadır və
    /// orada işləyir. İki ayrı çıxış düyməsi iki ayrı koddan keçirdi — biri
    /// <see cref="LogoutRequested"/> hadisəsinə, digəri <c>ShellViewModel</c>-in öz
    /// koduna. Sahibin qərarı (2026-09-22): kabinetdəki düymə silinsin, çıxış
    /// naviqasiyada qalsın.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _showLogoutInFooter = true;

    public event EventHandler? BreakRequested;
    /// <summary>Çıxış — SessionEnd event, PinPad-a qayıt.</summary>
    public event EventHandler? LogoutRequested;

    [RelayCommand]
    private void StartBreak() => BreakRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Logout() => LogoutRequested?.Invoke(this, EventArgs.Empty);

    // ═════════════════════ K-17: SELF-SERVICE ƏMƏLİYYATLARI ═════════════════════
    //
    // Bu ekran əvvəl SƏKKİZ kartın məlumatını göstərirdi, lakin cəmi İKİ əmri vardı
    // (fasilə, çıxış). Yəni işçi açıq növbəni GÖRÜRDÜ, amma götürə bilmirdi; məzuniyyət
    // balansını görürdü, amma sorğu verə bilmirdi. Python `EmployeeHomeScreen` 13 siqnal
    // yayır — aşağıdakılar həmin siyahının yazma əməliyyatlarıdır.
    //
    // Satıcı KİOSK LOCKDOWN-dadır (yan menyu yoxdur), ona görə bu əməliyyatlar məhz bu
    // ekrandan əlçatan OLMALIDIR — başqa yol yoxdur.

    /// <summary>
    /// Use case körpüsü. <c>null</c> olarsa əmrlər İŞLƏMİR və bunu istifadəçi GÖRÜR —
    /// sükutla heç nə etməyən düymə qoymuruq (K-15-dəki dərs).
    /// </summary>
    public KompasOS.UI.Services.Kiosk.IEmployeeSelfServiceActions? Actions { get; set; }

    /// <summary>Aktiv sessiyanın konteksti — əmrlər üçün tenant/mağaza/işçi kimliyi.</summary>
    public KompasOS.UI.Services.Kiosk.KioskHomeContext? Context { get; set; }

    /// <summary>Yenidən yükləmə — əməliyyatdan sonra kartlar təzələnsin.</summary>
    public Func<Task>? ReloadRequested { get; set; }

    /// <summary>Mətn soruşan dialoq (səbəb, sübut). Testdə əvəz olunur.</summary>
    public Func<string, string, int, string?> TextPrompt { get; set; } =
        (title, message, minLength) => Views.Shared.ReasonInputWindow.Prompt(title, message, minLength, HintFor(title));

    private const string EvidencePromptTitle = "Tapşırıq sübutu";
    private const string HandoffPromptTitle = "Növbə təhvili qeydi";

    /// <summary>
    /// Sahənin etiketi dialoqun MÖVZUSUNA uyğundur. Əvvəl hər dialoqda pəncərənin defoltu
    /// «Səbəb» görünürdü — sübut və təhvil qeydi dialoqunda da (canlı QA, 2026-09-26),
    /// işçi «nəyin səbəbini yazım?» deyə çaşırdı.
    /// </summary>
    private static string HintFor(string title) => title switch
    {
        EvidencePromptTitle => "Sübut (görülən işin izahı və ya şəkil linki)",
        HandoffPromptTitle => "Qeyd",
        _ => "Səbəb",
    };

    /// <summary>
    /// Siyahıdan seçim soruşan dialoq (hədəf filial). Testdə əvəz olunur.
    ///
    /// <para>
    /// <b>Açar NİYƏ <c>Guid?</c>-dir:</b> <c>ChoiceInputWindow.Prompt</c> ləğvdə
    /// <c>default(TKey)</c> qaytarır. Açar <c>Guid</c> olanda bu <see cref="Guid.Empty"/> idi və
    /// <c>Guid?</c>-yə çevriləndə «seçildi» kimi görünürdü — «Ləğv» basan işçidən yenə səbəb
    /// soruşulur, sonra MÖVCUD OLMAYAN filiala sorğu göndərilməyə çalışılırdı. Nullable
    /// açarda ləğv <c>null</c>-dur və iki hal ayrılır.
    /// </para>
    /// </summary>
    public Func<string, string, IReadOnlyList<(Guid Id, string Name)>, Guid?> ChoicePrompt { get; set; } =
        (title, message, options) => Views.Shared.ChoiceInputWindow.Prompt(
            title, message, options.Select(o => ((Guid?)o.Id, o.Name)).ToList());

    /// <summary>Bəli/Xeyr təsdiqi (hədiyyə sorğusu xal bloklayır). Testdə əvəz olunur.</summary>
    public Func<string, string, bool> ConfirmPrompt { get; set; } =
        (title, message) => Views.Shared.KompasDialog.Show(message, title,
            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes;

    /// <summary>Tarix aralığı soruşan dialoq. Testdə əvəz olunur.</summary>
    public Func<(DateOnly Start, DateOnly End)?> DateRangePrompt { get; set; } =
        () => Views.Shared.DateRangeInputWindow.Prompt(
            "İllik məzuniyyət sorğusu",
            "Məzuniyyətin başlanğıc və bitmə tarixini seçin. Sorğu HR təsdiqinə göndəriləcək.");

    /// <summary>Son əməliyyatın nəticəsi — ekranın altında görünür.</summary>
    [ObservableProperty] private string _actionStatus = "";

    [ObservableProperty] private bool _isActionBusy;

    [RelayCommand]
    private Task RequestAnnualLeave() => RunActionAsync(async (actions, ctx, storeId) =>
    {
        var range = DateRangePrompt();
        if (range is null) return null;

        return await actions.RequestAnnualLeaveAsync(
            ctx.Scope, storeId, ctx.EmployeeId, range.Value.Start, range.Value.End);
    }, requiresStore: false);

    [RelayCommand]
    private Task ClaimOpenShift(OpenShift? shift) => RunActionAsync(async (actions, ctx, storeId) =>
    {
        if (shift is null) return null;
        return await actions.ClaimOpenShiftAsync(ctx.Scope, storeId, shift.Id, ctx.EmployeeId);
    });

    [RelayCommand]
    private Task ReleaseOpenShift(OpenShift? shift) => RunActionAsync(async (actions, ctx, storeId) =>
    {
        if (shift is null) return null;

        // Səbəb MƏCBURİDİR: buraxılan növbə başqasının planına düşür, «niyə» sualı
        // menecerin növbəti addımını müəyyən edir.
        var reason = TextPrompt("Növbəni burax", "Buraxma səbəbini yazın.", 10);
        if (reason is null) return null;

        return await actions.ReleaseOpenShiftAsync(ctx.Scope, storeId, shift.Id, ctx.EmployeeId, reason);
    });

    [RelayCommand]
    private Task SubmitTaskEvidence(TaskRow? task) => RunActionAsync(async (actions, ctx, storeId) =>
    {
        if (task is null) return null;

        var evidence = TextPrompt(
            EvidencePromptTitle,
            $"«{task.Title}» üçün sübut (şəkil linki və ya izah).", 3);
        if (evidence is null) return null;

        return await actions.SubmitTaskEvidenceAsync(ctx.Scope, storeId, task.Id, ctx.EmployeeId, evidence);
    });

    [RelayCommand]
    private Task WithdrawTransferRequest() => RunActionAsync(async (actions, ctx, storeId) =>
    {
        if (TransferRequestId is not Guid requestId) return null;

        var reason = TextPrompt(
            "Köçürmə sorğusunu geri götür",
            "Geri götürmə səbəbini yazın (opsional deyil — HR-ın izi üçün).", 5);
        if (reason is null) return null;

        return await actions.WithdrawTransferAsync(ctx.Scope, storeId, requestId, ctx.EmployeeId, reason);
    });

    /// <summary>
    /// «Təhvil qeydi yaz» — növbəni bitirən işçi növbətiyə qeyd qoyur.
    /// <para>
    /// <b>Niyə DİALOQ, kartda daimi mətn sahəsi deyil</b> (Python ilə eyni səbəb): kiosk
    /// PAYLAŞILAN cihazdır — bir işçinin yarımçıq yazdığı qeyd növbətinin ekranında qalar və
    /// sükutla BAŞQASININ adından göndərilə bilərdi. Dialoq bağlananda məzmunu ilə birlikdə ölür.
    /// </para>
    /// <para>
    /// Minimum uzunluq <b>1</b>-dir, çünki DB CHECK-i və aqreqat da məhz onu tələb edir
    /// (<see cref="KompasOS.Core.Domain.ShiftHandoff.ShiftHandoffNote.MinNoteLength"/>).
    /// Ekranda daha sərt hədd qoymaq qaydanı ikinci yerdə yaşadardı. Yuxarı hədd Root
    /// parametridir və use case-də yoxlanılır — nəticə mətni həddi ÖZÜ deyir.
    /// </para>
    /// </summary>
    [RelayCommand]
    private Task LeaveHandoffNote() => RunActionAsync(async (actions, ctx, storeId) =>
    {
        var note = TextPrompt(
            HandoffPromptTitle,
            "Növbəti işçiyə çatdırılacaq qeyd (açıq tapşırıqlar, kassa vəziyyəti).",
            KompasOS.Core.Domain.ShiftHandoff.ShiftHandoffNote.MinNoteLength);
        if (note is null) return null;

        return await actions.LeaveHandoffNoteAsync(ctx.Scope, storeId, ctx.EmployeeId, note);
    });

    /// <summary>
    /// «Qəbul edirəm» — KONKRET sətrə yazılır.
    /// <para>
    /// <b>Toplu qəbul YOXDUR:</b> təhvil-qəbul hər qeyd üçün ayrıca faktdır — «hamısını qəbul
    /// et» düyməsi işçinin oxumadığı qeydi də oxunmuş kimi göstərərdi, halbuki qeydin mövzusu
    /// tez-tez kassa vəziyyətidir.
    /// </para>
    /// </summary>
    [RelayCommand]
    private Task AcknowledgeHandoffNote(HandoffNote? note) => RunActionAsync(async (actions, ctx, storeId) =>
    {
        if (note is null) return null;

        return await actions.AcknowledgeHandoffNoteAsync(ctx.Scope, storeId, note.Id, ctx.EmployeeId);
    });

    /// <summary>
    /// «Şəkli dəyiş» — Python ilə EYNİ davranış: yükləmə qatının hazır olmadığını AÇIQ deyir.
    ///
    /// <para>
    /// <b>Niyə saxta yükləmə qoyulmur:</b> Python-un kiosk yolu da
    /// (<c>presentation/app.py::_kiosk_photo_notice</c>) məhz bildiriş göstərir və şərhi
    /// səbəbi yazır — <c>employees.profile_photo_url</c> üçün yükləmə qatı yoxdur; mövcud
    /// olan (Google Drive) YALNIZ cərimə sübutuna bağlıdır. Mətn Python-dakı ilə eynidir:
    /// işçi eyni sualın cavabını kioskda və panel profilində FƏRQLİ eşitsəydi, ikisindən
    /// birinin nasaz olduğunu düşünərdi.
    /// </para>
    /// </summary>
    /// <summary>
    /// Xal detalını açır/bağlayır. Açılanda sətirlər SERVER dövrünə görə oxunur.
    /// </summary>
    [RelayCommand]
    private Task TogglePointsDetail() => RunActionAsync(async (actions, ctx, _) =>
    {
        // Kart gizlidirsə sətirlər də oxunmur — «görmək = səlahiyyət» (kart satış etməyən
        // rolda ümumiyyətlə render olunmur, bu isə ikinci qat müdafiədir).
        if (!ctx.EarnsSalesPoints) return null;

        if (IsPointsDetailOpen)
        {
            IsPointsDetailOpen = false;
            PointsDetail.Clear();
            OnPropertyChanged(nameof(HasPointsDetail));
            return null;
        }

        var rows = await actions.ListOwnPointsAsync(ctx.Scope, ctx.EmployeeId);
        PointsDetail.Clear();
        foreach (var r in rows) PointsDetail.Add(r);
        IsPointsDetailOpen = true;
        OnPropertyChanged(nameof(HasPointsDetail));

        // Boş siyahı SÜKUTLA qalmır: «detal açdım, heç nə yoxdur» halı izah edilir.
        return rows.Count == 0 ? "Bu dövrdə xal hərəkəti yoxdur." : null;
    });

    /// <summary>Hədiyyə bölməsini açır/bağlayır. Açılanda balans, kataloq və sorğular SERVERDƏN oxunur.</summary>
    [RelayCommand]
    private Task ToggleRewards() => RunActionAsync(async (actions, ctx, _) =>
    {
        // Xal kartı olmayan rolda hədiyyə bölməsi də yoxdur — «görmək = səlahiyyət».
        if (!ctx.EarnsSalesPoints) return null;

        if (IsRewardsOpen)
        {
            IsRewardsOpen = false;
            RewardOffers.Clear();
            RewardRequests.Clear();
            RewardsStatus = "";
            return null;
        }

        await LoadRewardsAsync(actions, ctx);
        IsRewardsOpen = true;
        return null;
    }, requiresStore: false);

    /// <summary>
    /// Hədiyyə istəyir. Sətir KOMANDA PARAMETRİ ilə gəlir, seçimdən yox — siyahı yenilənəndə
    /// seçim başqa sətrə sürüşə bilər və ikinci klik başqa hədiyyəni istəyərdi.
    /// </summary>
    [RelayCommand]
    private Task RequestReward(RewardOfferRow? offer) => RunActionAsync(async (actions, ctx, _) =>
    {
        if (offer is null || !ctx.EarnsSalesPoints) return null;
        if (!ConfirmPrompt("Hədiyyə sorğusu",
                $"«{offer.Name}» üçün {offer.CostPoints} xal bloklansın?\n\n" +
                "Sorğu hədiyyə ilə məşğul olan şəxsə göndəriləcək. Rədd edilsə xal geri qayıdır."))
            return null;

        var message = await actions.RequestRewardAsync(ctx.Scope, ctx.EmployeeId, offer.Id);
        await LoadRewardsAsync(actions, ctx);
        IsRewardsOpen = true;
        return message;
    }, requiresStore: false);

    private async Task LoadRewardsAsync(
        KompasOS.UI.Services.Kiosk.IEmployeeSelfServiceActions actions, KompasOS.UI.Services.Kiosk.KioskHomeContext ctx)
    {
        var view = await actions.GetMyRewardsAsync(ctx.Scope, ctx.EmployeeId);
        ApplyRewards(view);
    }

    /// <summary>Saf proyeksiya — testlər WPF-siz çağırır.</summary>
    internal void ApplyRewards(KompasOS.Core.UseCases.MyRewardsView view)
    {
        RewardOffers.Clear();
        foreach (var r in view.Offer) RewardOffers.Add(RewardOfferRow.From(r, view.AvailablePoints));
        RewardRequests.Clear();
        foreach (var r in view.Requests) RewardRequests.Add(RewardRequestRow.From(r));

        RewardsStatus = view.Offer.Count == 0
            ? "Hələ hədiyyə əlavə edilməyib."
            : view.Offer.All(o => o.CostPoints > view.AvailablePoints)
                ? $"İstifadə edilə bilən xalınız: {view.AvailablePoints}. Ən ucuz hədiyyə üçün hələ çatmır — xallar sonrakı aylarda üstünə gəlir."
                : $"İstifadə edilə bilən xalınız: {view.AvailablePoints}.";
        OnPropertyChanged(nameof(HasRewardOffers));
        OnPropertyChanged(nameof(HasRewardRequests));
    }

    [RelayCommand]
    private void ChangePhoto() =>
        ActionStatus = "Profil şəkli üçün yükləmə hələ konfiqurasiya edilməyib. " +
                       "Şəkli administratorunuz təyin edə bilər.";

    [RelayCommand]
    private Task RequestTransfer() => RunActionAsync(async (actions, ctx, storeId) =>
    {
        // Açıq sorğu varsa ikincisi onsuz da bloklanır (use case qaydası) — istifadəçini
        // dialoqdan keçirib sonra rədd etmək əvəzinə səbəbi DƏRHAL deyirik.
        if (TransferRequestId is not null)
            return "Artıq baxılan köçürmə sorğunuz var — əvvəlcə onu geri götürün.";

        var destinations = await actions.ListTransferDestinationsAsync(ctx.Scope, storeId);
        if (destinations.Count == 0)
            return "Köçürmə üçün başqa aktiv filial tapılmadı — şirkətdə sizin filialınızdan başqa "
                + "aktiv filial yoxdur. Yeni filial «Mağazalar» bölməsindən əlavə olunur.";

        var target = ChoicePrompt(
            "Filial köçürmə sorğusu",
            "Hansı filiala keçmək istəyirsiniz? Sorğu HR baxışına göndəriləcək.",
            destinations);
        if (target is not Guid toStoreId) return null;

        var reason = TextPrompt("Köçürmə səbəbi", "Niyə köçmək istədiyinizi yazın.", 10);
        if (reason is null) return null;

        return await actions.RequestTransferAsync(ctx.Scope, storeId, toStoreId, ctx.EmployeeId, reason);
    });

    /// <summary>
    /// Ortaq icra qabığı: hazırlıq yoxlaması → əməliyyat → nəticə mətni → yenidən yükləmə.
    /// <para>
    /// İstisna SIZMIR — bu ekran kiosk terminalındadır və tutulmamış istisna prosesi
    /// öldürərdi (K-10/K-11 ilə eyni dərs). Nəticə <c>null</c> olarsa istifadəçi dialoqu
    /// ləğv edib: status dəyişmir.
    /// </para>
    /// </summary>
    /// <param name="requiresStore">
    /// <c>false</c> — əməliyyat filialsız işçi üçün də mənalıdır və <c>storeId</c> olaraq
    /// <see cref="Guid.Empty"/> ötürülür.
    ///
    /// <para>
    /// <b>Niyə bayraq, niyə qapının özünü götürmək yox:</b> fasilə, açıq növbə və köçürmə
    /// HƏQİQƏTƏN filial tələb edir — qapı onlar üçün qalmalıdır. Məzuniyyət isə etmir:
    /// CEO, HR və Admin heç bir filiala bağlı deyil, lakin onların da məzuniyyəti var və
    /// təsdiq HR-dadır (sahibin qərarı, 2026-09-22).
    /// </para>
    /// </param>
    private async Task RunActionAsync(
        Func<KompasOS.UI.Services.Kiosk.IEmployeeSelfServiceActions,
             KompasOS.UI.Services.Kiosk.KioskHomeContext, Guid, Task<string?>> action,
        bool requiresStore = true)
    {
        if (IsActionBusy) return;

        if (Actions is null || Context is null)
        {
            ActionStatus = "Bu terminal əməliyyatlar üçün konfiqurasiya olunmayıb.";
            return;
        }
        var storeId = Context.StoreId ?? Guid.Empty;
        if (requiresStore && storeId == Guid.Empty)
        {
            // MƏTN HƏR İKİ SAHİBƏ UYĞUNDUR. Əvvəl «Terminal mağazaya bağlanmayıb» yazılırdı
            // — kiosk terminalında doğru, «Mənim günüm»də isə YANLIŞ ünvan idi: orada
            // terminal yoxdur, sadəcə İSTİFADƏÇİNİN hesabı filiala bağlı deyil (CEO, HR,
            // Admin belədir). İstifadəçi olmayan avadanlıq problemini axtarırdı.
            ActionStatus = "Filial təyin edilməyib — bu əməliyyat filial tələb edir. "
                + "Hesabınız hər hansı filiala bağlı deyilsə HR-la əlaqə saxlayın.";
            return;
        }

        try
        {
            IsActionBusy = true;
            var message = await action(Actions, Context, storeId).ConfigureAwait(true);
            if (message is null) return; // istifadəçi ləğv etdi
            ActionStatus = message;

            if (ReloadRequested is not null) await ReloadRequested().ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException ex) { ActionStatus = ex.Message; }
        catch (InvalidOperationException ex) { ActionStatus = ex.Message; }
        catch (Exception ex) { ActionStatus = UserFacingError.Describe(ex, "Əməliyyat alınmadı"); }
        finally { IsActionBusy = false; }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // KART PROYEKSİYALARI — saf funksiyalar (I/O yoxdur, `now` xaricdən verilir).
    // Loader onları UI thread-də çağırır; testlər isə WPF-siz çağıra bilir.
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// «Cərimələr» kartını doldurur.
    /// <para>
    /// <b>Giriş siyahısı YALNIZ işçiyə görünən cərimələr olmalıdır</b>
    /// (<see cref="Fine.IsVisibleToEmployee"/>) — süzgəc repository portundadır
    /// (<c>IFineRepository.ListVisibleForEmployeeAsync</c>). Burada təkrar müdafiə olaraq
    /// yenə yoxlanılır: <c>PENDING_REVIEW</c> sətri gəlsə, sükutla ATILIR, çünki bu ekranda
    /// yanlış cərimə göstərməkdənsə heç nə göstərmək düzgündür.
    /// </para>
    /// <para>
    /// <b>Böyük rəqəm = hələ MAAŞDAN KƏSİLMƏMİŞ məbləğ</b> (<c>ExportedPeriod is null</c>),
    /// ömürlük cəm yox: işçinin bu kartdan gözlədiyi cavab «maaşımdan nə qədər kəsiləcək»
    /// sualıdır. Ömürlük cəm illər keçdikcə mənasız böyüyərdi.
    /// </para>
    /// <para>
    /// <b>Məbləğ <see cref="Fine.Amount"/>-dur</b>, <see cref="Fine.OriginalAmount"/> yox —
    /// etirazı qismən qəbul olunmuş (<c>REDUCED</c>) cərimə AZALDILMIŞ məbləği göstərməlidir.
    /// </para>
    /// </summary>
    /// <param name="now">Server vaxtı (<c>IServerClock</c>). Lokal saat İSTİFADƏ OLUNMUR.</param>
    /// <param name="timeTrusted">Server vaxtı təsdiqlənməyibsə etiraz sayğacı GÖSTƏRİLMİR —
    /// yanlış saatla «1 gün qalıb» yazmaq işçini müddəti buraxmağa apara bilər.</param>
    public void ApplyFines(IReadOnlyList<Fine> fines, DateTimeOffset now, bool timeTrusted)
    {
        ArgumentNullException.ThrowIfNull(fines);

        var outstandingCount = 0;
        decimal outstandingTotal = 0m;
        Fine? latest = null;
        DateTimeOffset? soonestAppealClose = null;

        foreach (var f in fines)
        {
            // Müdafiənin ikinci qatı — port pozulsa belə icmaldakı cərimə işçiyə çıxmır.
            if (!f.IsVisibleToEmployee) continue;

            if (f.ExportedPeriod is null && f.Amount.IsPositive)
            {
                outstandingCount++;
                outstandingTotal += f.Amount.Amount;
            }

            var stamp = f.PublishedAt ?? f.IssuedAt;
            if (latest is null || stamp > (latest.PublishedAt ?? latest.IssuedAt))
                latest = f;

            // Ən TEZ bağlanan açıq pəncərə — işçinin ilk itirəcəyi hüquq odur.
            if (f.AppealWindowClosesAt is DateTimeOffset closes && closes > now &&
                (soonestAppealClose is null || closes < soonestAppealClose.Value))
                soonestAppealClose = closes;
        }

        FinesCount = outstandingCount;
        FinesTotalText = FormatAzn(outstandingTotal);
        LatestFineNote = latest is null ? null : DescribeFine(latest);

        if (!timeTrusted)
        {
            HasAppealCountdown = false;
            AppealDaysLeft = 0;
            if (soonestAppealClose is not null)
                FinesStatus = "Server vaxtı təsdiqlənmədiyi üçün etiraz müddəti göstərilmir.";
            return;
        }

        if (soonestAppealClose is DateTimeOffset close)
        {
            // Yuxarı yuvarlaqlaşdırma: 4 saat qalıbsa «0 gün» yazmaq müddətin bitdiyi
            // təəssüratı yaradar. Qalan hər başlanmış gün 1 sayılır.
            AppealDaysLeft = (int)Math.Ceiling((close - now).TotalDays);
            HasAppealCountdown = true;
        }
        else
        {
            AppealDaysLeft = 0;
            HasAppealCountdown = false;
        }
    }

    /// <summary>«İllik məzuniyyət» kartı. <paramref name="balance"/> <c>null</c> olduqda
    /// «0 gün» GÖSTƏRİLMİR — balans sətri açılmayıb deməkdir, bu isə «məzuniyyətin bitib»
    /// demək deyil (bax <c>IAnnualLeaveRepository.GetBalanceAsync</c>).</summary>
    public void ApplyAnnualLeave(AnnualLeaveBalance? balance)
    {
        if (balance is null)
        {
            AnnualLeaveDaysTotal = 0;
            AnnualLeaveDaysUsed = 0;
            AnnualLeaveDaysAvailable = 0;
            AnnualLeaveStatus = "Bu il üçün məzuniyyət balansı təyin edilməyib — HR ilə əlaqə saxlayın.";
            return;
        }

        // Tam günlər HR təsdiq ekranı ilə EYNİ qaydadan gəlir (bax AnnualLeaveBalance.AvailableWholeDays).
        // Əvvəl burada ən yaxın tama yuvarlaqlaşdırılırdı: canlı QA-da (2026-09-28) qalıq 2.58 idi,
        // kart «3 gün» göstərirdi, HR ekranı isə «2.58» — işçi 3 gün istəsəydi təsdiq «balans
        // çatmır» ilə düşərdi. Göstərilən rəqəm həqiqətən götürülə bilən gün olmalıdır.
        AnnualLeaveDaysTotal = balance.TotalWholeDays;
        AnnualLeaveDaysUsed = balance.UsedWholeDays;
        AnnualLeaveDaysAvailable = balance.AvailableWholeDays;
        AnnualLeaveStatus = "";
    }

    /// <summary>Gözləyən illik məzuniyyət sorğusu (və ya <c>null</c>) — kartın «gözləyir» sətri.</summary>
    public void ApplyAnnualLeavePending(AnnualLeaveRequest? pending)
        => AnnualLeavePendingText = pending is null
            ? ""
            : $"Gözləyən sorğu: {pending.StartDate:dd.MM.yyyy} – {pending.EndDate:dd.MM.yyyy} (HR təsdiqini gözləyir)";

    /// <summary>Cərimə sətrinin insan oxuyan təsviri: «Gecikmə — 04 Avqust (ləğv edilib)».</summary>
    private static string DescribeFine(Fine f)
    {
        var stamp = (f.PublishedAt ?? f.IssuedAt).ToLocalTime();
        var label = $"{SourceLabel(f.Source)} — {stamp.ToString("dd MMMM", AzCulture)}";
        return f.Status switch
        {
            FineStatus.Reversed => label + " (ləğv edilib)",
            FineStatus.Reduced => label + " (azaldılıb)",
            _ => label,
        };
    }

    private static string SourceLabel(FineSource s) => s switch
    {
        FineSource.AutoDelay => "İcazədən gecikmə",
        FineSource.AutoLateArrival => "İşə gecikmə",
        FineSource.ManualCamera => "Kamera qeydi",
        // Naməlum mənbə uydurulmur — enum adı göstərilir ki, HR-a müraciətdə istinad olsun.
        _ => s.ToString(),
    };

    /// <summary>Ay adları üçün Azərbaycan mədəniyyəti. <c>InvariantGlobalization</c> rejimində
    /// və ya ICU olmayan mühitdə <c>GetCultureInfo</c> istisna atır — statik sahə initializer-i
    /// atsaydı BÜTÜN VM tipi yüklənməzdi (TypeInitializationException), yəni bir format detalı
    /// ekranı tamamilə çökdürərdi. Ona görə fallback invariant-dır.</summary>
    private static readonly CultureInfo AzCulture = ResolveAzCulture();

    private static CultureInfo ResolveAzCulture()
    {
        try { return CultureInfo.GetCultureInfo("az-Latn-AZ"); }
        catch (CultureNotFoundException) { }
        try { return CultureInfo.GetCultureInfo("az"); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    private static string FormatAzn(decimal amount) =>
        amount.ToString("0.##", CultureInfo.InvariantCulture) + " ₼";

    /// <summary>
    /// <b>YALNIZ DİZAYN ÖNBAXIŞI ÜÇÜN.</b> Bu metodu iş axınından ÇAĞIRMAQ OLMAZ —
    /// rəqəmlər uydurmadır və heç bir işçiyə aid deyil. Kartların vizual sıxlığını
    /// (uzun mətn, çox sətir) yoxlamaq üçün saxlanılır; real yükləmə
    /// <see cref="KompasOS.UI.Services.Kiosk.EmployeeHomeDataLoader"/> tərəfindən edilir.
    /// <para>
    /// Python <c>preview_data</c> ekvivalenti.
    /// </para>
    /// </summary>
    public void LoadDesignPreviewData()
    {
        Tasks.Clear();
        Tasks.Add(new TaskRow(Guid.NewGuid(), "Vitrin yenilənməsi", "Bu gün", false));
        Tasks.Add(new TaskRow(Guid.NewGuid(), "Anbar sayımı", "Sabah", false));
        Tasks.Add(new TaskRow(Guid.NewGuid(), "Müştəri geri-zəngi", "Bu həftə", false));

        PointsTotal = 1240;
        MonthlyDelta = 180;
        ToNextReward = 760;

        FinesCount = 1;
        FinesTotalText = "25 ₼";
        LatestFineNote = "Gecikmə — 04 Avqust";
        AppealDaysLeft = 3;
        HasAppealCountdown = true;

        AnnualLeaveDaysTotal = 30;
        AnnualLeaveDaysUsed = 8;
        AnnualLeaveDaysAvailable = 22;

        TransferRequestStatus = "Baxılır";

        HandoffNotes.Clear();
        HandoffNotes.Add(new HandoffNote(Guid.NewGuid(), "14.08 · 18:00", "Anbarda 3 kartongun yerini dəyiş"));

        OpenShifts.Clear();
        OpenShifts.Add(new OpenShift(Guid.NewGuid(), "14.08.2026 · Cüm", "Səhər · 09:00–18:00"));

        Announcements.Clear();
        Announcements.Add(new Announcement("Bayram iş qrafiki",
            "20-22 Avqust tarixlərində iş saatları 10:00–19:00 olaraq dəyişdirilib.",
            "Bütün mağazalar", "12.08.2026 09:00"));
    }
}

// K-17: sətirlər əvvəl YALNIZ göstərmə mətni daşıyırdı — ID yox idi, ona görə heç bir
// əməliyyat onlara bağlana bilmirdi. `Id` əlavə olundu ki, «Götür / Burax / Sübut göndər»
// düymələri konkret sətri use case-ə ötürə bilsin.
public sealed record TaskRow(Guid Id, string Title, string DueLabel, bool IsDone);
public sealed record HandoffNote(Guid Id, string TimeLabel, string Text);
public sealed record OpenShift(Guid Id, string DateLabel, string WorkModeLabel);
public sealed record Announcement(string Title, string Message, string ScopeText, string DateLabel);

/// <summary>
/// «Yaxınlaşan günlər» sətri. <see cref="DateLabel"/> yalnız GÜN və AY-dır (məsələn
/// «03 Yanvar») — İL QƏSDƏN YOXDUR: doğum ili həssas sahədir və bu ekranda yaş göstərilmir.
/// </summary>
public sealed record UpcomingDay(string Name, string DateLabel, string WhenLabel);

/// <summary>Seçilə bilən hədiyyə — «İstə» düyməsi yalnız xal çatanda aktivdir.</summary>
public sealed record RewardOfferRow(Guid Id, string Name, int CostPoints, string StockLabel, bool CanAfford)
{
    public string CostLabel => $"{CostPoints} xal";

    public static RewardOfferRow From(KompasOS.Core.Domain.Rewards.Reward r, int availablePoints) => new(
        r.Id, r.Name, r.CostPoints,
        r.Stock is { } s ? $"{s} ədəd qalıb" : "",
        r.CostPoints <= availablePoints);
}

/// <summary>
/// İşçinin öz sorğusu. Vəziyyət mətni domendən gəlir
/// (<see cref="KompasOS.Core.Domain.Rewards.RedemptionStatusExtensions.ToAzLabel"/>) — icraçının
/// ekranı ilə eyni sözlər.
/// </summary>
public sealed record RewardRequestRow(string Name, string PointsLabel, string DateLabel, string StatusLabel, string? Note)
{
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    public static RewardRequestRow From(KompasOS.Core.Domain.Rewards.RewardRedemption r) => new(
        r.RewardName,
        $"{r.PointsSpent} xal",
        r.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture),
        r.Status.ToAzLabel(),
        r.Status == KompasOS.Core.Domain.Rewards.RedemptionStatus.Rejected ? $"Səbəb: {r.DecisionNote}" : null);
}
