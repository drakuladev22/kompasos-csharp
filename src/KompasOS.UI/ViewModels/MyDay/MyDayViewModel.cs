using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Kiosk;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.MyDay;

/// <summary>
/// «MƏNİM GÜNÜM» — işçinin öz gününü proqramın İÇİNDƏN idarə etdiyi bölmə.
///
/// <para>
/// <b>Niyə yarandı:</b> davamiyyət, fasilə və icazə sorğusu YALNIZ kiosk qabığından
/// mümkün idi — <c>MorningCheckInUseCase</c>-in bütün proqramda tək çağıranı
/// <c>KioskShellViewModel</c> idi. Nəticədə satıcı adi proqrama girəndə öz fasiləsinə
/// belə çıxa bilmirdi; kiosk isə tam ekran qabıq açıb maşını ələ keçirirdi, halbuki
/// işçi eyni kompüterdə 1C də işlədir.
/// </para>
///
/// <para>
/// <b>Fasilə boyu KompasOS kilidlənir (sahibin qərarı, 2026-09-26).</b> Əvvəl burada
/// kilid yox idi və «Fasiləyə çıx» sətri yazıb eyni ekrana qayıdırdı — işçi fasilədə
/// olduğunu və qalan vaxtını görmürdü. İndi kiosk terminalındakı kimi tam ekran fasilə
/// ekranı açılır (<see cref="BreakLockViewModel"/>): geri sayım + qayıdış yalnız PIN və
/// üz təsdiqi ilə. Kilid yalnız KompasOS pəncərəsinə aiddir — `Topmost` yoxdur, yəni
/// digər proqramlar (1C) əlçatan qalır; iş günü boyu isə heç nə kilidlənmir.
/// </para>
///
/// <para>
/// <b>PIN NİYƏ HƏLƏ DƏ SORUŞULUR:</b> istifadəçi adı/parol ilə giriş SESSİYANI açır,
/// PIN isə hər KONKRET əməliyyatı təsdiqləyir. Açıq qalmış kompüterin yanından keçən
/// kimsə başqasının adına fasilə aça bilməməlidir — domen qaydası da (üz qapısı,
/// gecikmə hesablaması) PIN-ə bağlıdır.
/// </para>
///
/// <para>
/// <b>PIN KİMİ YOXLANILIR:</b> <see cref="IKioskPinAuthenticator"/> ilə — eyni,
/// sınaqdan keçmiş yol. Lakin nəticə aktorun ÖZ kimliyi ilə tutuşdurulur: başqasının
/// PIN-i əməliyyatı onun adına yazmır (bu, kiosk tərəfində də düzəldilmiş qüsurdur).
/// </para>
/// </summary>
public partial class MyDayViewModel : ObservableObject
{
    private readonly IServiceProvider _sp;
    private readonly ICurrentActorContext _actor;
    private readonly IAttendanceEventLogger _attendance;
    private readonly EmployeeHomeDataLoader _loader;
    private readonly IKioskPinAuthenticator _pinAuth;
    private readonly IConfigManager _config;
    private readonly ILogger<MyDayViewModel> _log;

    /// <summary>
    /// Kartların özü. <see cref="EmployeeHomeViewModel"/> kiosk üçün yazılmışdı, lakin
    /// WPF-dən başqa heç nəyə bağlı deyil — 8 kartın hamısı burada olduğu kimi işləyir,
    /// ona görə İKİNCİ nüsxə yazılmır.
    /// </summary>
    public EmployeeHomeViewModel Home { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public MyDayViewModel(
        IServiceProvider sp,
        ICurrentActorContext actor,
        IAttendanceEventLogger attendance,
        EmployeeHomeDataLoader loader,
        IKioskPinAuthenticator pinAuth,
        IConfigManager config,
        ILogger<MyDayViewModel> log)
    {
        _sp = sp ?? throw new ArgumentNullException(nameof(sp));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _attendance = attendance ?? throw new ArgumentNullException(nameof(attendance));
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        _pinAuth = pinAuth ?? throw new ArgumentNullException(nameof(pinAuth));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        // ────────── KARTLARIN ƏMƏLİYYAT KÖRPÜSÜ ──────────
        //
        // NƏ SINMIŞDI. Kiosk qabığı `EmployeeHomeViewModel`-ə DÖRD bağlantı qururdu:
        // `BreakRequested`, `LogoutRequested`, `Actions`+`Context`, `ReloadRequested`.
        // Bu ekran yalnız BİRİNCİSİNİ qurmuşdu. Nəticədə:
        //
        //   • «Çıxış» düyməsi hadisə atırdı, ONU TUTAN YOX İDİ → tam sükut. (Abunəlik
        //     sonradan quruldu, lakin o da işləmirdi — bax aşağıdakı
        //     `ShowLogoutInFooter` şərhi. 2026-09-22-də düymənin ÖZÜ götürüldü);
        //   • «Köçürmə istə», xal, məzuniyyət sorğusu, açıq növbə — bütün kart əmrləri
        //     `RunActionAsync`-in birinci qapısına çırpılırdı: «Bu terminal əməliyyatlar
        //     üçün konfiqurasiya olunmayıb». Halbuki konfiqurasiya deyil, BAĞLANTI
        //     çatmırdı — mesaj istifadəçini mövcud olmayan problemi axtarmağa göndərirdi;
        //   • əməliyyatdan sonra kartlar təzələnmirdi.
        //
        // `Actions`/`Context` konstruktorda deyil, `LoadAsync`-də qurulur: kontekst
        // aktorun scope-undan asılıdır və login-dən SONRA məlum olur.
        // Kart altlığındakı «Fasiləyə çıx» BURADA gizlədilir: eyni düymə ekranın yuxarı
        // zolağındadır və ikisi yanaşı görünürdü.
        Home.ShowBreakInFooter = false;

        // «Çıxış» da BURADA gizlədilir (sahibin qərarı, 2026-09-22): sistemdən çıxış
        // yan menyunun altındadır və orada işləyir. Bu ekrandakı nüsxə AYRI koddan
        // keçirdi və heç nə etmirdi — səbəbi `LogoutRequested` abunəliyinin altında
        // yazılıb. İki çıxış yolunu saxlayıb birini düzəltmək əvəzinə biri silinir.
        Home.ShowLogoutInFooter = false;

        Home.BreakRequested += (_, _) => _ = StartBreakAsync();

        FaceGate = VerifyFaceAsync;
    }

    // ═════════════════════ TEST QAPILARI ═════════════════════
    //
    // Prodda WPF modallarıdır. Fasilə axını PIN → üz → növ → soyuma → kilid ardıcıllığıdır
    // və sıranın özü qaydadır (məs. soyuma rədd edəndə davamiyyət hadisəsi YAZILMAMALIDIR).
    // Bunu yalnız modallar əvəz olunanda davranış testi ilə sübut etmək mümkündür.

    /// <summary>PIN soruşan dialoq (başlıq, mətn) → PIN və ya ləğvdə <c>null</c>.</summary>
    internal Func<string, string, string?> PinPrompt { get; set; } =
        (title, message) => SecretInputWindow.PromptExistingPin(title, message);

    /// <summary>Fasilə növü seçimi → növ id-si və ya ləğvdə <c>null</c>.</summary>
    internal Func<string, string, IReadOnlyList<(Guid? Key, string Label)>, Guid?> ChoicePrompt { get; set; } =
        (title, message, options) => ChoiceInputWindow.Prompt(title, message, options.ToList());

    /// <summary>Üz qapısı → rədd səbəbi və ya keçiddə <c>null</c>.</summary>
    internal Func<TenantScope, FaceGatePoint, Task<string?>> FaceGate { get; set; }

    /// <summary>
    /// Fasilə ekranını MODAL göstərir — qayıdış və ya sessiyanın bitməsi ilə bağlanana
    /// qədər qayıtmır.
    /// </summary>
    internal Action<BreakLockViewModel, Func<DateTimeOffset>> ShowBreakLock { get; set; } =
        (vm, now) => new KompasOS.UI.Views.MyDay.BreakLockWindow(vm, now).ShowDialog();

    /// <summary>
    /// Fasilə axını gedirmi (kilid açıqdır və ya açılır). Eyni anda iki axın olmamalıdır:
    /// kartların yenilənməsi (`LoadAsync`) açıq fasiləni bərpa etməyə çalışır, «Fasiləyə
    /// çıx» isə yenisini açır — ikisi toqquşsa ekran iki dəfə açılardı.
    /// </summary>
    private int _breakFlowActive;

    [RelayCommand]
    public async Task LoadAsync()
    {
        // Əl ilə yeniləmə köhnə nəticə mətnini təmizləyir. Əməliyyatların öz yeniləməsi
        // isə `RefreshAsync`-dən keçir və mətni SAXLAYIR (bax həmin metodun izahı).
        StatusMessage = null;
        if (!await RefreshAsync().ConfigureAwait(true)) return;

        await ResumeOpenBreakAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Kartları və kimliyi yenidən yükləyir. <c>false</c> — ekranın məzmunu yoxdur (Root).
    ///
    /// <para>
    /// <b>Nəticə mətnini SİLMİR (2026-09-26 düzəlişi).</b> Əvvəl bu kod <c>LoadAsync</c>-in
    /// içində idi və sonunda <c>StatusMessage</c>-i şərtsiz yenidən yazırdı: filialı olan
    /// işçi üçün <c>null</c>. Fasilə əməliyyatı isə nəticəsini yazıb DƏRHAL bu metodu
    /// çağırırdı — yəni «icazə açıldı», «soyuma müddəti: 40 dəq» kimi hər cavab bir anda
    /// silinirdi. İstifadəçi növü seçib «eyni ekrana qayıdırdı» və heç nə görmürdü.
    /// </para>
    /// </summary>
    private async Task<bool> RefreshAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            // Root vendor pilləsidir — onun davamiyyəti yoxdur. Boş kartlar əvəzinə
            // səbəb yazılır, çünki «heç nə yoxdur» burada yanlış cavabdır.
            StatusMessage = "Bu bölmə işçinin öz günüdür — vendor Root sessiyasında məzmunu yoxdur.";
            return false;
        }

        try
        {
            IsBusy = true;
            Home.DateLabel = DateTime.Now.ToString("dd MMM yyyy · HH:mm");

            await ResolveOwnStoreAsync(scope).ConfigureAwait(true);
            await ApplyIdentityAsync(scope).ConfigureAwait(true);
            var ctx = new KioskHomeContext(
                scope, _actor.ActorId, OwnStoreId,
                EarnsSalesPoints: KompasOS.Core.Domain.SalesPoints.SalesPointsEligibility.Applies(
                    _actor.ActorRole, _me?.Position?.IsStoreTier ?? false));

            Home.Context = ctx;
            Home.Actions = _sp.GetService<IEmployeeSelfServiceActions>();
            Home.ReloadRequested = LoadAsync;

            if (Home.Actions is null)
                _log.LogWarning("MYDAY_ACTIONS_MISSING — kart əmrləri işləməyəcək.");

            await _loader.LoadAsync(Home, ctx).ConfigureAwait(true);

            // Mağazasız rol (CEO/HR) burada şəxsi əməliyyat apara bilməz — səbəb
            // ƏVVƏLCƏDƏN deyilir, düyməni basandan sonra yox.
            if (OwnStoreId is null)
                StatusMessage = "Hesabınız heç bir filiala bağlı deyil — fasilə, köçürmə və növbə "
                    + "əməliyyatları filial tələb edir. HR-dan filial təyin etməsini xahiş edin.";
            return true;
        }
        catch (Exception ex)
        {
            // `LoadAsync` özü istisna atmır (hər kart öz səbəbini göstərir) — bura yalnız
            // kontekst qurulmasının xətası düşə bilər.
            _log.LogWarning(ex, "MYDAY_LOAD_FAILED emp={Emp}", _actor.ActorId);
            StatusMessage = UserFacingError.Describe(ex, "Məlumat yüklənmədi");
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// «Fasiləyə çıx» — ADDIM 1. Sıra: PIN → üz → növ → icazə (soyuma/hədd) → davamiyyət
    /// hadisəsi → fasilə ekranı.
    ///
    /// <para>
    /// <b>Sıra niyə belədir.</b> Əvvəl davamiyyət hadisəsi (<c>BREAK_START</c>) növ
    /// seçilməmişdən və soyuma yoxlanmamışdan ƏVVƏL yazılırdı: soyuma icazəni rədd etsə
    /// belə jurnalda «fasiləyə çıxdı» qalırdı, ekran isə heç nə demirdi. İndi icazə
    /// AÇILMAYIBSA heç nə yazılmır və səbəb göstərilir — işçi hələ yerindədir, fiziki
    /// olaraq heç nə baş verməyib.
    /// </para>
    ///
    /// <para>
    /// <b>Açıq fasilə varsa YENİSİ açılmır</b> — mövcud olanın ekranı bərpa olunur. Bu,
    /// proqram fasilə vaxtı bağlanıb açılanda da işləyir (bax <see cref="ResumeOpenBreakAsync"/>).
    /// </para>
    /// </summary>
    [RelayCommand]
    public async Task StartBreakAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Vendor Root sessiyasında fasilə əməliyyatı yoxdur.";
            return;
        }

        if (OwnStoreId is not Guid store)
        {
            // Mağaza MƏCBURİDİR: icazə sorğusu mağaza sərhədinə bağlıdır və cərimə hansı
            // mağazaya yazılacağını bilməlidir. Sahibsiz sətir yaratmaqdansa açıq imtina.
            StatusMessage = "Hesabınız heç bir filiala bağlı deyil — fasilə qeydə alına bilməz. "
                + "HR-dan filial təyin etməsini xahiş edin.";
            return;
        }

        if (Interlocked.CompareExchange(ref _breakFlowActive, 1, 0) != 0) return;
        try
        {
            StatusMessage = null;

            var leaves = _sp.GetService<LeaveVerificationUseCase>();
            if (leaves is null)
            {
                StatusMessage = "Fasilə açıla bilmir — icazə modulu bu quraşdırmada qoşulmayıb.";
                return;
            }

            IsBusy = true;
            var existing = await leaves.GetOwnOpenLeaveAsync(scope.TenantId, _actor.ActorId).ConfigureAwait(true);
            IsBusy = false;
            if (existing is not null)
            {
                await ContinueExistingBreakAsync(scope, existing).ConfigureAwait(true);
                return;
            }

            var pin = PinPrompt("Fasiləyə çıxış", "Təsdiqləmək üçün PIN-inizi daxil edin.");
            if (pin is null) return;

            IsBusy = true;
            var pinError = await VerifyOwnPinAsync(pin).ConfigureAwait(true);
            if (pinError is not null) { StatusMessage = pinError; return; }

            // ÜZ QAPISI — PIN-dən SONRA, əməliyyatdan ƏVVƏL.
            //
            // PIN «nə bildiyini», üz «kim olduğunu» yoxlayır. Təkcə PIN kifayət etmir:
            // paylaşılan mağaza kompüterində dörd rəqəmi yanındakı adam da görür, yəni
            // başqasının adına fasilə açmaq mümkün olardı — həmin adamın cəriməsi isə
            // VERİFİKASİYA olunmuş vaxta görə hesablanır.
            var faceRefusal = await FaceGate(scope, FaceGatePoint.Step1).ConfigureAwait(true);
            if (faceRefusal is not null) { StatusMessage = faceRefusal; return; }
            IsBusy = false;

            var picked = await PickLeaveTypeAsync(scope.TenantId).ConfigureAwait(true);
            if (picked is null)
            {
                // Kataloq boşdursa səbəbi `PickLeaveTypeAsync` onsuz da yazıb.
                StatusMessage ??= "Fasilə növü seçilmədi — heç nə qeydə alınmadı.";
                return;
            }

            IsBusy = true;
            var opened = await leaves.OpenLeaveAsync(
                scope.TenantId, _actor.ActorId, store,
                employeeIsInStore: true,
                leaveTypeId: picked.Value.TypeId).ConfigureAwait(true);

            if (opened.Outcome is not (LeaveVerificationOutcome.Ok or LeaveVerificationOutcome.AlreadyOpen)
                || opened.Request is null)
            {
                _log.LogInformation("MYDAY_BREAK_REFUSED emp={Emp} outcome={Outcome}", _actor.ActorId, opened.Outcome);
                StatusMessage = DescribeRefusal(opened);
                return;
            }

            // Davamiyyət jurnalı XAM qeyddir; icazə sətri isə təsdiq + cərimə axınıdır.
            // Jurnal yazısı sınsa fasilə DAYANDIRILMIR — icazə artıq açılıb və cərimə ondan
            // hesablanır. Səbəb fasilə ekranında görünür.
            var journalNotice = await TryLogAttendanceAsync(
                scope.TenantId, store, AttendanceEventType.BreakStart).ConfigureAwait(true);

            _log.LogInformation("MYDAY_BREAK_STARTED emp={Emp} leave={Leave} allowance={Allowance}",
                _actor.ActorId, opened.Request.Id, opened.Request.AllowanceMinutes);

            IsBusy = false;
            await ShowLockAsync(
                scope, opened.Request, picked.Value.Label,
                JoinNotices(DescribeWarning(opened.Warning), journalNotice)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MYDAY_BREAK_FAILED emp={Emp}", _actor.ActorId);
            StatusMessage = UserFacingError.Describe(ex, "Fasilə əməliyyatı tamamlanmadı");
        }
        finally
        {
            IsBusy = false;
            Interlocked.Exchange(ref _breakFlowActive, 0);
        }
    }

    /// <summary>
    /// Ekran açılanda açıq fasilə varsa fasilə ekranını bərpa edir.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> fasilə ekranı yaddaşda yaşayır. Proqram fasilə vaxtı bağlansa
    /// və ya sessiya hərəkətsizlikdən bitsə (nahar fasiləsi idle həddindən uzundur),
    /// işçi yenidən girəndə ekran olmazdı, icazə isə 🔵 qalardı — qayıdışı qeyd etməyin
    /// yolu itərdi. Burada PIN SORUŞULMUR: fasilə artıq açılıb; qayıdış isə ekranın
    /// özündə PIN + üz tələb edir.
    /// </para>
    ///
    /// <para>
    /// Oxu xətası UDULUR (loglanır): kartlar onsuz da yüklənib, bərpa isə növbəti
    /// yeniləmədə və ya «Fasiləyə çıx» basılanda yenidən yoxlanılır.
    /// </para>
    /// </summary>
    private async Task ResumeOpenBreakAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot || OwnStoreId is null) return;

        var leaves = _sp.GetService<LeaveVerificationUseCase>();
        if (leaves is null) return;

        if (Interlocked.CompareExchange(ref _breakFlowActive, 1, 0) != 0) return;
        try
        {
            var open = await leaves.GetOwnOpenLeaveAsync(scope.TenantId, _actor.ActorId).ConfigureAwait(true);
            if (open is null || open.Status != KompasOS.Core.Domain.Leaves.LeaveStatus.Outside) return;

            _log.LogInformation("MYDAY_BREAK_RESUMED emp={Emp} leave={Leave}", _actor.ActorId, open.Id);
            var label = await ResolveLeaveTypeLabelAsync(scope.TenantId, open.LeaveTypeId).ConfigureAwait(true);
            await ShowLockAsync(scope, open, label, notice: null).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "MYDAY_BREAK_RESUME_FAILED emp={Emp}", _actor.ActorId);
        }
        finally { Interlocked.Exchange(ref _breakFlowActive, 0); }
    }

    /// <summary>
    /// «Fasiləyə çıx» basılıb, lakin açıq icazə artıq var.
    /// 🔵 — ekran bərpa olunur; 🟡/⚠️ — qayıdış artıq qeydə alınıb, təsdiq gözlənilir.
    /// </summary>
    private async Task ContinueExistingBreakAsync(TenantScope scope, KompasOS.Core.Domain.Leaves.LeaveRequest open)
    {
        if (open.Status == KompasOS.Core.Domain.Leaves.LeaveStatus.Outside)
        {
            var label = await ResolveLeaveTypeLabelAsync(scope.TenantId, open.LeaveTypeId).ConfigureAwait(true);
            await ShowLockAsync(scope, open, label, notice: null).ConfigureAwait(true);
            return;
        }

        // Yeni fasilə təsdiqdən SONRA açıla bilər (use-case də eyni qaydanı tətbiq edir —
        // `AlreadyOpen`). Səbəbi ƏVVƏLCƏDƏN demək PIN və üz yoxlamasını boşa çıxarmır.
        StatusMessage = "Əvvəlki fasilənizin qayıdışı kamera operatorunun təsdiqini gözləyir — "
            + "yeni fasilə təsdiqdən sonra açıla bilər.";
    }

    /// <summary>
    /// Fasilə ekranını açır və bağlanana qədər gözləyir.
    ///
    /// <para>
    /// <b>Sessiya fasilə vaxtı bitərsə</b> (hərəkətsizlik həddi nahar fasiləsindən qısadır)
    /// ekran QAYIDIŞSIZ bağlanır: proqram giriş ekranına keçir, icazə isə 🔵 qalır və
    /// yenidən girişdən sonra <see cref="ResumeOpenBreakAsync"/> ekranı bərpa edir.
    /// Alternativ — fasilə boyu sessiyanı süni «aktiv» saxlamaq — Root-un hərəkətsizlik
    /// parametrini sükutla ləğv edərdi.
    /// </para>
    /// </summary>
    private async Task ShowLockAsync(
        TenantScope scope, KompasOS.Core.Domain.Leaves.LeaveRequest leave, string label, string? notice)
    {
        var offset = await ServerClockOffsetAsync().ConfigureAwait(true);
        var policy = await LoadPinPolicyAsync(scope).ConfigureAwait(true);

        var lockVm = new BreakLockViewModel(
            Home.EmployeeName, label, leave.RequestedTime, leave.AllowanceMinutes, policy,
            pin => TryReturnAsync(pin), notice);

        var lifecycle = _sp.GetService<ISessionLifecycle>();
        var ui = SynchronizationContext.Current;
        void OnSessionEnded(object? sender, SessionEndedEventArgs e)
        {
            const string reason = "Sessiya bitdi — fasiləniz açıq qalır. Yenidən daxil olanda "
                + "fasilə ekranı bərpa olunacaq.";
            if (ui is null) lockVm.Abort(reason);
            else ui.Post(_ => lockVm.Abort(reason), null);
        }

        if (lifecycle is not null) lifecycle.SessionEnded += OnSessionEnded;
        try
        {
            ShowBreakLock(lockVm, () => DateTimeOffset.UtcNow + offset);
        }
        finally
        {
            if (lifecycle is not null) lifecycle.SessionEnded -= OnSessionEnded;
        }

        StatusMessage = lockVm.ResultMessage;
        if (lockVm.IsCompleted) await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Fasilə ekranındakı PIN — ADDIM 2 (qayıdış). Sıra: PIN → üz → qayıdış qeydi →
    /// davamiyyət hadisəsi.
    ///
    /// <para>
    /// <b>Ekran nə vaxt AÇIQ qalır:</b> PIN səhvdir, üz tanınmadı, server saatı
    /// təsdiqlənməyib və ya qayıdış yazılmadı — işçi yenidən cəhd edir. Kimlik təsdiqlənmədən
    /// ekranı bağlamaq fasiləni başqasının bitirməsinə yol açardı.
    /// </para>
    ///
    /// <para>
    /// <b>Ekran nə vaxt BAĞLANIR:</b> qayıdış yazıldı; VƏ YA qayıdılacaq açıq fasilə artıq
    /// yoxdur (rəhbər ləğv edib, başqa terminaldan qeyd olunub). İkinci halda saxlamaq
    /// işçini heç vaxt bitməyəcək kilidə salardı.
    /// </para>
    /// </summary>
    private async Task<BreakReturnAttempt> TryReturnAsync(string pin)
    {
        var scope = _actor.ActingScope;

        var pinError = await VerifyOwnPinAsync(pin).ConfigureAwait(true);
        if (pinError is not null) return BreakReturnAttempt.Stay(pinError);

        var faceRefusal = await FaceGate(scope, FaceGatePoint.Step2).ConfigureAwait(true);
        if (faceRefusal is not null) return BreakReturnAttempt.Stay(faceRefusal);

        var leaves = _sp.GetService<LeaveVerificationUseCase>();
        if (leaves is null)
            return BreakReturnAttempt.Release(
                "Qayıdış qeyd olunmadı — icazə modulu qoşulmayıb. Kamera operatoruna bildirin.");

        try
        {
            var claimed = await leaves.ClaimReturnAsync(scope.TenantId, _actor.ActorId).ConfigureAwait(true);
            _log.LogInformation("MYDAY_BREAK_RETURN emp={Emp} outcome={Outcome}", _actor.ActorId, claimed.Outcome);

            switch (claimed.Outcome)
            {
                case LeaveVerificationOutcome.Ok:
                    var journalNotice = OwnStoreId is Guid store
                        ? await TryLogAttendanceAsync(scope.TenantId, store, AttendanceEventType.BreakEnd).ConfigureAwait(true)
                        : null;
                    const string returned = "Qayıdışınız qeyd olundu — kamera operatorunun təsdiqi gözlənilir.";
                    return BreakReturnAttempt.Release(JoinNotices(returned, journalNotice) ?? returned);

                case LeaveVerificationOutcome.NotFound:
                case LeaveVerificationOutcome.InvalidState:
                    return BreakReturnAttempt.Release(
                        "Açıq fasilə tapılmadı — qayıdış artıq qeydə alınıb və ya fasilə ləğv edilib.");

                case LeaveVerificationOutcome.UntrustedClock:
                    return BreakReturnAttempt.Stay(
                        "Server saatı təsdiqlənməyib — qayıdış qeydə alına bilmədi. Bir az sonra yenidən cəhd edin.");

                default:
                    return BreakReturnAttempt.Stay($"Qayıdış qeydə alınmadı ({claimed.Outcome}) — yenidən cəhd edin.");
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MYDAY_BREAK_RETURN_FAILED emp={Emp}", _actor.ActorId);
            return BreakReturnAttempt.Stay(UserFacingError.Describe(ex, "Qayıdış qeydə alınmadı — yenidən cəhd edin"));
        }
    }

    // ÇIXIŞ BU EKRANDA YOXDUR — sahibin qərarı (2026-09-22).
    //
    // Burada `LogoutAsync` vardı: `ISessionLifecycle.EndAsync`-i çağırıb qalanını
    // `SessionEnded` hadisəsinə etibar edirdi. Hadisə isə YALNIZ taymaut və uzaqdan
    // ləğv yollarında atılır (`EndAndNotifyAsync`), `UserSignOut`-da YOX — yəni düymə
    // serverdəki sessiyanı ləğv edir, istifadəçini isə ekranda saxlayırdı. Jurnalda
    // `SESSION_REVOKED reason=UserSignOut` görünür, ardınca `SESSION_ENDED` yoxdur.
    //
    // Düymə silindi (`Home.ShowLogoutInFooter = false`) və bu kod ONUNLA BİRLİKDƏ
    // götürüldü: çatılmayan çıxış yolunu saxlamaq növbəti oxuyanı «çıxış iki yerdədir»
    // deyə yanıldardı. Sistemdən çıxışın yeganə yolu yan menyudakı düymədir
    // (`ShellViewModel.SignOutAsync`) — o, `EndAsync`-dən SONRA aktoru özü təmizləyir
    // və login ekranına keçir, yəni hadisədən asılı deyil.

    /// <summary>
    /// PIN aktorun ÖZÜNÜNKÜDÜRMÜ. Rədd səbəbini qaytarır; keçid halında <c>null</c>.
    /// Doğru PIN, lakin başqa işçinin PIN-i — RƏDD edilir: davamiyyət və cərimə yazıları
    /// həmin adamın adına düşərdi.
    /// </summary>
    private async Task<string?> VerifyOwnPinAsync(string pin)
    {
        var cfg = await _config.LoadAsync().ConfigureAwait(true);
        if (cfg?.TenantId is not Guid tenantId)
            return "Konfiqurasiyada şirkət kimliyi yoxdur — PIN yoxlanıla bilmədi.";

        var result = await _pinAuth.AuthenticateAsync(tenantId, storeId: null, pin).ConfigureAwait(true);
        if (result.Outcome != KioskAuthOutcome.Success)
            return result.DiagnosticMessage ?? "PIN qəbul edilmədi.";

        if (result.EmployeeId != _actor.ActorId)
        {
            _log.LogWarning(
                "MYDAY_PIN_MISMATCH session={Session} pinOwner={Owner} — rədd edildi.",
                _actor.ActorId, result.EmployeeId);
            return "Bu PIN başqa işçiyə aiddir — yalnız öz PIN-inizlə təsdiqləyə bilərsiniz.";
        }

        return null;
    }

    /// <summary>
    /// Fasilə addımında üz təsdiqi. Rədd səbəbini qaytarır; keçid halında <c>null</c>.
    ///
    /// <para>
    /// <b>Qeydiyyatı OLMAYAN işçi buraxılır</b> (<c>NotApplicable</c>): üz qeydiyyatı hələ
    /// hamıda tamamlanmayıb və olmayan şeyi tələb etmək adamı öz fasiləsindən məhrum
    /// edərdi. Qapı yalnız qeydiyyatı OLANLARA tətbiq olunur — eyni qayda girişdədir.
    /// </para>
    ///
    /// <para>
    /// <b>Servis DI-da yoxdursa qapı işləmir</b> (test qoşqusu). Xəta halında isə
    /// FAIL-CLOSED: kameranı söndürüb fasilə açmaq/bağlamaq mümkün olmamalıdır.
    /// </para>
    /// </summary>
    private async Task<string?> VerifyFaceAsync(TenantScope scope, FaceGatePoint point)
    {
        var face = _sp.GetService<KompasOS.Infrastructure.FaceControl.FaceVerificationService>();
        if (face is null) return null;

        try
        {
            var result = await face.VerifyAsync(scope, _actor.ActorId, point).ConfigureAwait(true);

            _log.LogInformation("MYDAY_FACE_GATE point={Point} outcome={Outcome} score={Score:F3}",
                point, result.Outcome, result.Score);

            return result.Outcome switch
            {
                FaceGateOutcome.Allowed or FaceGateOutcome.AllowedLowConfidence => null,
                FaceGateOutcome.NotApplicable => null,

                // Səbəb servisdəndir — «kamera görüntü vermir» / «üz görünmür» / «üz tanınmadı».
                FaceGateOutcome.Retry =>
                    string.IsNullOrWhiteSpace(result.Reason)
                        ? KompasOS.Infrastructure.FaceControl.FaceVerificationService.MismatchReason
                        : result.Reason,
                FaceGateOutcome.Locked =>
                    "Üz yoxlaması müvəqqəti kilidlənib. Rəhbərinizə müraciət edin.",
                FaceGateOutcome.ManualApprovalRequired or FaceGateOutcome.DualControlRequired =>
                    "Üz yoxlaması əl ilə təsdiq tələb edir — rəhbərinizə müraciət edin.",

                _ => "Üz təsdiqi keçmədi — əməliyyat aparılmadı. "
                     + (string.IsNullOrWhiteSpace(result.Reason) ? string.Empty : result.Reason),
            };
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MYDAY_FACE_GATE_FAILED point={Point} emp={Emp}", point, _actor.ActorId);
            return UserFacingError.Describe(ex, "Üz yoxlaması aparıla bilmədi — əməliyyat dayandırıldı");
        }
    }

    /// <summary>
    /// Davamiyyət jurnalına yazır. Uğursuzluqda istisna ATMIR, görünən mətn qaytarır —
    /// jurnal xam qeyddir, onun xətası fasiləni (icazə sətrini) geri almamalıdır.
    /// </summary>
    private async Task<string?> TryLogAttendanceAsync(Guid tenantId, Guid storeId, AttendanceEventType type)
    {
        try
        {
            await _attendance.LogAsync(new AttendanceEvent(
                tenantId, _actor.ActorId, storeId, type, DateTimeOffset.UtcNow)).ConfigureAwait(true);
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MYDAY_ATTENDANCE_LOG_FAILED type={Type} emp={Emp}", type, _actor.ActorId);
            return UserFacingError.Describe(ex, "Davamiyyət jurnalına yazılmadı");
        }
    }

    /// <summary>İcazə AÇILMAYANDA işçiyə görünən səbəb.</summary>
    private static string DescribeRefusal(LeaveOpenResult opened) => opened.Outcome switch
    {
        LeaveVerificationOutcome.CooldownActive =>
            $"{CooldownRuleLabel(opened.CooldownRule)} ən azı {opened.CooldownRemainingMinutes} dəqiqə "
            + "ara olmalıdır — fasilə açılmadı. Bu müddət bitəndən sonra yenidən cəhd edin.",
        LeaveVerificationOutcome.UntrustedClock =>
            "Server saatı təsdiqlənməyib — fasilə açılmadı (gecikmə hesablana bilməzdi).",
        LeaveVerificationOutcome.NotInStore =>
            "Sistem sizi mağazada görmür — fasilə açılmadı. Rəhbərinizə bildirin.",
        LeaveVerificationOutcome.QuotaUnavailable =>
            "Fasilə limitləri oxunmadı — fasilə açılmadı. Bir az sonra yenidən cəhd edin.",
        _ => $"Fasilə açılmadı ({opened.Outcome}).",
    };

    /// <summary>
    /// Bloklayan soyuma qaydasının işçiyə görünən adı — kiosk ekranı ilə EYNİ mətn.
    /// <c>None</c> növ deyil, ümumi qaydadır (bütün icazələr arasındakı döşəmə).
    /// </summary>
    private static string CooldownRuleLabel(KompasOS.Core.Domain.Leaves.BreakKind rule) => rule switch
    {
        KompasOS.Core.Domain.Leaves.BreakKind.Lunch => "İki nahar fasiləsi arasında",
        KompasOS.Core.Domain.Leaves.BreakKind.Tea => "İki çay fasiləsi arasında",
        _ => "İki fasilə arasında",
    };

    /// <summary>Hədd aşılması BLOKLAMIR (SPEC) — sətir açılır, xəbərdarlıq ekranda görünür.</summary>
    private static string? DescribeWarning(LeaveQuotaWarning warning) => warning switch
    {
        LeaveQuotaWarning.BreakLimitExceeded => "Bu gün üçün fasilə sayı həddi aşıldı — rəhbərinizə bildirilir.",
        LeaveQuotaWarning.MonthlyLimitExceeded => "Aylıq icazə həddiniz aşıldı — rəhbərinizə bildirilir.",
        _ => null,
    };

    private static string? JoinNotices(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return string.IsNullOrWhiteSpace(second) ? null : second;
        return string.IsNullOrWhiteSpace(second) ? first : first + "\n" + second;
    }

    /// <summary>
    /// Server saatı ilə yerli saatın fərqi — yalnız geri sayımın GÖRÜNTÜSÜ üçün.
    /// Oxunmasa sıfır: ekran yerli saatla işləyir, qərarlar isə onsuz da serverdədir.
    /// </summary>
    private async Task<TimeSpan> ServerClockOffsetAsync()
    {
        try
        {
            var clock = _sp.GetService<IServerClock>();
            if (clock is null) return TimeSpan.Zero;
            var (now, _) = await clock.NowAsync().ConfigureAwait(true);
            return now.ToUniversalTime() - DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "MYDAY_SERVER_OFFSET_FAILED");
            return TimeSpan.Zero;
        }
    }

    /// <summary>
    /// PIN uzunluğu — Root parametri (<c>PIN_MIN_LENGTH</c>/<c>PIN_MAX_LENGTH</c>). Oxunmasa
    /// defolt aralıq: pad açılmamış qalmaqdansa defoltla işləsin (kiosk ilə eyni qərar).
    /// </summary>
    private async Task<PinPolicy> LoadPinPolicyAsync(TenantScope scope)
    {
        try
        {
            var limits = _sp.GetService<KompasOS.Core.Domain.Policies.ISystemLimits>();
            return limits is null
                ? PinPolicy.Default
                : await PinPolicy.LoadAsync(limits, scope).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "MYDAY_PIN_POLICY_LOAD_FAILED — defolt uzunluq aralığı işlədilir.");
            return PinPolicy.Default;
        }
    }

    /// <summary>Bərpa olunan fasilənin adı — kataloqdan; tapılmasa «Fasilə».</summary>
    private async Task<string> ResolveLeaveTypeLabelAsync(Guid tenantId, Guid? leaveTypeId)
    {
        if (leaveTypeId is not Guid id) return "Fasilə";
        try
        {
            var catalog = _sp.GetService<CatalogManagementUseCase>();
            if (catalog is null) return "Fasilə";
            var types = await catalog.ListLeaveTypesForSelectionAsync(tenantId).ConfigureAwait(true);
            return types.FirstOrDefault(t => t.Id == id)?.Name ?? "Fasilə";
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "MYDAY_LEAVE_TYPE_LABEL_FAILED type={Type}", id);
            return "Fasilə";
        }
    }

    /// <summary>
    /// Bu ekranın işlədiyi filial — <b>İŞÇİNİN ÖZ filialı</b>.
    ///
    /// <para>
    /// <b>Nə sınmışdı.</b> Filial yalnız <c>StoreScope</c>-dan oxunurdu: «əhatəmdə TƏK
    /// mağaza varsa odur, yoxsa <c>null</c>». Bu, kiosk terminalının məntiqidir — orada
    /// MAŞIN bir mağazaya bağlıdır. Şəxsi kabinet isə İŞÇİNİN öz səhifəsidir və onun
    /// filialı öz kadr qeydindədir.
    /// </para>
    ///
    /// <para>
    /// Nəticə ölçüldü (canlı baza): HR admininin <c>employees.store_id</c> sütununda
    /// filialı VAR, lakin rolu çox-filiallı olduğu üçün <c>StoreScope</c> «AllStores»
    /// idi və <c>SingleStore()</c> <c>null</c> qaytarırdı. Yəni məzuniyyət sorğusu,
    /// filial köçürməsi və təhvil qeydi ONUN ÜÇÜN DƏ işləmirdi — halbuki filialı bəlli idi.
    /// </para>
    ///
    /// <para>
    /// Sıra: əvvəl <c>StoreScope</c> (mağazaya bağlı rol üçün ən dəqiq və sorğusuz),
    /// sonra kadr qeydi. İkisi də boşdursa <c>null</c> — CEO kimi filialı OLMAYAN hesab
    /// üçün doğru cavab budur və ekran səbəbi açıq yazır.
    /// </para>
    /// </summary>
    private Guid? OwnStoreId => _resolvedStoreId ?? SingleStore();

    /// <summary>Kadr qeydindən oxunmuş filial — <see cref="LoadAsync"/> doldurur.</summary>
    private Guid? _resolvedStoreId;

    /// <summary>Aktorun əhatəsində TƏK mağaza varsa odur (mağazaya bağlı rollar).</summary>
    private Guid? SingleStore()
    {
        var ids = _actor.CurrentStoreScope.StoreIds;
        return ids.Count == 1 ? ids.Single() : null;
    }

    /// <summary>
    /// İşçinin öz kadr qeydindən filialını oxuyur.
    ///
    /// <para>
    /// Xəta UDULUR: filial yalnız əməliyyat düymələri üçün lazımdır, kartların özü
    /// (cərimə, xal, elan) onsuz da yüklənir. Oxu sınsa ekran işləməyə davam etməlidir.
    /// </para>
    /// </summary>
    private async Task ResolveOwnStoreAsync(TenantScope scope)
    {
        try
        {
            var repo = _sp.GetService<IEmployeeRepository>();
            if (repo is null) return;

            // Kadr qeydi HƏR halda oxunur — filial əhatədən gəlsə belə, ad və vəzifə
            // yalnız buradadır (bax `ApplyIdentityAsync`). Əvvəl əhatədə tək mağaza
            // olanda oxu tamamilə atlanırdı.
            _me = await repo.GetByIdAsync(scope.TenantId, _actor.ActorId).ConfigureAwait(true);
            _resolvedStoreId = SingleStore() is not null ? null : _me?.StoreId;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "MYDAY_OWN_STORE_RESOLVE_FAILED emp={Emp}", _actor.ActorId);
        }
    }

    /// <summary>Bu yüklənişdə oxunmuş öz kadr qeydi (ad, vəzifə, filial).</summary>
    private KompasOS.Core.Domain.Employees.Employee? _me;

    /// <summary>
    /// «Şəxsi kabinet» başlığı: AD, vəzifə, filial.
    ///
    /// <para>
    /// <b>Nə sınmışdı (QA rol gəzintisində görüldü, 2026-09-21).</b> Başlıq
    /// <c>RoleDisplayName.For(role)</c> ilə doldurulurdu — HƏM ad sətrinə, HƏM vəzifə
    /// sətrinə. Nəticədə işçi öz kabinetində adını yox, rolunu İKİ DƏFƏ görürdü:
    /// «Satıcı» / «Satıcı · —». Yanındakı header isə adı düzgün göstərirdi, yəni ekran
    /// özü ilə ziddiyyətdə idi.
    /// </para>
    ///
    /// <para>
    /// Səbəb köhnəlmiş şərh idi: «ad <c>ICurrentActorContext</c>-də yoxdur». Doğrudur —
    /// lakin ad öz kadr qeydindədir və o qeyd BU metoddan əvvəl onsuz da oxunur
    /// (<see cref="ResolveOwnStoreAsync"/>). Əlavə sorğu yoxdur.
    /// </para>
    ///
    /// <para>
    /// Oxu sınsa rol adına düşülür — boş başlıq «yüklənmədi» kimi oxunardı.
    /// </para>
    /// </summary>
    private async Task ApplyIdentityAsync(TenantScope scope)
    {
        var fallback = RoleDisplayName.For(_actor.ActorRole);

        Home.EmployeeName = string.IsNullOrWhiteSpace(_me?.FullName) ? fallback : _me!.FullName;
        Home.PositionName = string.IsNullOrWhiteSpace(_me?.Position?.NameAz) ? fallback : _me!.Position.NameAz;

        var storeId = _me?.StoreId ?? SingleStore();
        if (storeId is not Guid id) { Home.StoreName = "—"; return; }

        try
        {
            // Filial ADI, xam GUID yox — `EmployeeProfileViewModel` ilə eyni mənbə və
            // eyni səbəb: «0C479900» istifadəçi üçün mənasızdır.
            var stores = _sp.GetService<IBenchmarkMetricProvider>();
            if (stores is null) { Home.StoreName = "—"; return; }

            var all = await stores.ActiveStoresAsync(scope).ConfigureAwait(true);
            Home.StoreName = all.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : id.ToString("N")[..8].ToUpperInvariant();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "MYDAY_STORE_NAME_FAILED store={Store}", id);
            Home.StoreName = "—";
        }
    }

    /// <summary>
    /// Fasilə növünü seçdirir. Kioskdan FƏRQLİ olaraq ləğv YOL VERİLİR: orada işçi artıq
    /// fiziki çıxmışdı, burada isə hələ heç nə yazılmayıb.
    /// </summary>
    private async Task<(Guid? TypeId, int Minutes, string Label)?> PickLeaveTypeAsync(Guid tenantId)
    {
        var catalog = _sp.GetService<CatalogManagementUseCase>();
        if (catalog is null) return (null, 0, "Fasilə");

        var types = await catalog.ListLeaveTypesForSelectionAsync(tenantId).ConfigureAwait(true);
        if (types.Count == 0)
        {
            StatusMessage = "İcazə növü kataloqu boşdur — «Kataloqlar» ekranından əlavə edin.";
            return null;
        }

        var chosen = ChoicePrompt(
            "Fasilə növü",
            "Fasilənin növünü seçin — icazə müddəti buna görə hesablanır.",
            types.Select(t => ((Guid?)t.Id, $"{t.Name} — {t.DefaultDurationMinutes} dəq")).ToList());
        if (chosen is null) return null;

        var match = types.FirstOrDefault(t => t.Id == chosen);
        return match is null ? null : (match.Id, match.DefaultDurationMinutes, match.Name);
    }
}
