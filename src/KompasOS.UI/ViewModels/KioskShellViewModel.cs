using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.Leaves;   // LeaveVerificationOutcome
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Kiosk;
using KompasOS.UI.Views.Kiosk;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Python `start_kiosk()` axınının VM ekvivalenti (app.py:5338).
/// State machine: PinPad → (uğurlu PIN + SessionStart audit) → Home
/// Home → (Break PIN → BreakStart + Lock) → BreakEnd → Home
/// Home → (Logout PIN → SessionEnd) → PinPad
/// Ctrl+Shift+Q → ExitRequested → KioskWindow təsdiq dialoqu ilə bağlanır
///
/// **Senior review #1 + #27 fix**: hardcoded "1234" PIN silindi — real
/// <see cref="IKioskPinAuthenticator"/> istifadə olunur (Argon2 verify + PinThrottle +
/// MachineIdentity). Uydurma GUID-lər əvəzinə DB-dən gələn real employee metadata
/// istifadə olunur; audit yazıları həqiqi tenant/store/employee ID-ləri ilə imzalanır.
///
/// <para>
/// <b>Çökmə qarşısı (K-10, K-11).</b> Bu ekran tətbiqin ƏN ÇOX İŞLƏNƏN yoludur və
/// terminal kimi işləyir — bir istisna bütün mağazanı işsiz qoyur. Ona görə:
/// <list type="number">
/// <item>Heç bir hadisə handler-i <c>async void</c> DEYİL — hamısı
/// <see cref="RunGuarded"/>-dan keçir və istisna «tutulmamış» vəziyyətə çıxmır
/// (<c>App.xaml.cs</c> tutulmamış istisnanı <c>Handled = false</c> ilə ötürür → proses ölür).</item>
/// <item>Şəbəkə/DB xətası ekranda GÖRÜNƏN mətnə çevrilir — sükutla udulmur.</item>
/// <item>Qayıdış kilidi SƏRHƏDLİ təkrar edir: əvvəlki <c>while(true)</c> dialoq dərhal
/// bağlananda UI thread-i 100% CPU-da sonsuz fırladırdı.</item>
/// </list>
/// </para>
/// </summary>
public partial class KioskShellViewModel : ObservableObject
{
    private readonly IServiceProvider _sp;
    private readonly IAttendanceEventLogger _attendance;
    private readonly IKioskPinAuthenticator _pinAuth;
    private readonly IConfigManager _config;
    private readonly ILogger<KioskShellViewModel> _log;

    [ObservableProperty] private UserControl? _currentSurface;

    private KioskPinPadViewModel? _pinPadVm;
    private EmployeeHomeViewModel? _homeVm;
    private ActiveSession? _session;
    // Konkret sessiyanın PIN-i BreakDialog verify üçün RAM-da saxlanır — Argon2 verify
    // gecikməsi break-də (~150ms hər dəfə) UX-i pozar. Session bitəndə boşaldılır.
    // Cəm hash-lənmiş (Argon2 output, tam pepper ilə) — plaintext yaddaşda deyil.
    private string? _sessionPinHashForBreak;
    private string _sessionPinPepper = string.Empty;

    // Kiosk axını lock-lu — Break və Logout async event handler-ləri paralel gələ bilər
    // (istifadəçi iki düymə eyni anda basa bilər). Cari implementasiya: `_session`-ə
    // toxunan bütün əməliyyatlar bu SemaphoreSlim ilə seriyalaşdırılır.
    private readonly System.Threading.SemaphoreSlim _sessionGate = new(1, 1);

    /// <summary>
    /// Qayıdış kilidinin maksimum təkrar sayı. <c>while(true)</c> idi: dialoq dərhal
    /// <c>false</c> qaytaranda (owner pəncərə bağlanıb, resurs yüklənmir və s.) döngü
    /// UI thread-də sonsuz fırlanır və terminal donurdu — istifadəçi üçün bu, çökmüş
    /// proqramdan fərqlənmir. Limit tükənəndə səbəb ekranda GÖRÜNÜR.
    /// </summary>
    private const int MaxBreakEndPromptAttempts = 10;

    /// <summary>Təkrarlar arası fasilə — döngü UI thread-ini boğmasın deyə. Testdə qısaldılır.</summary>
    internal TimeSpan BreakEndRetryDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    public event EventHandler? ExitRequested;

    /// <summary>
    /// Test seam — prodda modal <see cref="BreakPinDialog"/> açır. Konstruktorda qurulur,
    /// çünki defolt realizasiya <see cref="VerifySessionPin"/>-ə (instans üzvü) bağlıdır.
    /// </summary>
    internal Func<BreakPinDialogMode, string, string, bool, bool> ShowPinPrompt { get; set; }

    /// <summary>Test seam — WPF səthlərinin qurulması (testdə <c>null</c> səth qaytarılır).</summary>
    internal Func<KioskPinPadViewModel, UserControl?> CreatePinPadSurface { get; set; }
        = vm => new KioskPinPadView(vm);

    /// <summary>Test seam — bax <see cref="CreatePinPadSurface"/>.</summary>
    internal Func<EmployeeHomeViewModel, UserControl?> CreateHomeSurface { get; set; }
        = vm => new EmployeeHomeView(vm);

    public KioskShellViewModel(
        IServiceProvider sp,
        IAttendanceEventLogger attendance,
        IKioskPinAuthenticator pinAuth,
        IConfigManager config,
        ILogger<KioskShellViewModel> log)
    {
        _sp = sp;
        _attendance = attendance;
        _pinAuth = pinAuth;
        _config = config;
        _log = log;
        ShowPinPrompt = (mode, title, subtitle, allowCancel) =>
        {
            var dialog = new BreakPinDialog(mode, title, subtitle, allowCancel)
            {
                VerifyPin = VerifySessionPin,
            };
            // Qayıdış kilidində geri sayım — yalnız icazə sətri AÇILIBSA (başlanğıc və
            // güzəşt yalnız onda bəllidir). Açılmayıbsa kilid əvvəlki kimi sayğacsızdır.
            if (mode == BreakPinDialogMode.BreakEnd && CurrentBreakCountdown is { } c)
                dialog.ShowCountdown(c.StartedAt, c.AllowanceMinutes, () => DateTimeOffset.UtcNow + c.ServerOffset);
            return dialog.ShowDialog() == true;
        };
    }

    /// <summary>
    /// Gedən fasilənin geri sayım məlumatı — qayıdış kilidi açıq olduğu müddətdə dolu.
    /// <c>internal</c>-dır ki, test kilidin HANSI fasilə ilə açıldığını yoxlaya bilsin.
    /// </summary>
    internal BreakCountdown? CurrentBreakCountdown { get; private set; }

    /// <param name="StartedAt">İcazənin SERVER vaxtı ilə açılış anı.</param>
    /// <param name="AllowanceMinutes">Serverin həll etdiyi güzəşt.</param>
    /// <param name="ServerOffset">Server − yerli saat fərqi (yalnız görüntü üçün).</param>
    internal sealed record BreakCountdown(DateTimeOffset StartedAt, int AllowanceMinutes, TimeSpan ServerOffset);

    /// <summary>
    /// Kiosk-ı PIN pad ekranından başladır. Sinxron çağırış nöqtəsi
    /// (<c>KioskLauncher</c>) — <b>artıq <c>async void</c> deyil</b>: konfiqurasiya oxunuşu
    /// düşəndə istisna tutulmamış qalır və prosesi öldürürdü.
    /// </summary>
    public void StartOnPinPad() => RunGuarded(StartOnPinPadAsync, "KIOSK_START");

    internal async Task StartOnPinPadAsync()
    {
        string? terminal = null;
        try
        {
            var cfg = await _config.LoadAsync().ConfigureAwait(true);
            terminal = ShortDeviceLabel(cfg?.DeviceUuid);
        }
        catch (Exception ex)
        {
            // Konfiqurasiya oxunmadı — PIN pad YENƏ DƏ açılır (terminal adı naməlum qalır),
            // çünki bağlı ekran mağazanı tamamilə işsiz qoyardı. Səbəb PIN pad-də görünür.
            _log.LogError(ex, "KIOSK_CONFIG_LOAD_FAILED — PIN pad terminal adı olmadan açılır");
        }

        _pinPadVm = new KioskPinPadViewModel
        {
            StoreName = "Kiosk",
            TerminalName = terminal ?? "Terminal",
        };

        // PIN UZUNLUĞU SİYASƏTİ — Root parametrindən.
        //
        // Pad əvvəl uzunluğu sabit 4 sayırdı; HR isə 4–8 rəqəmli PIN yarada bilirdi və
        // 6 rəqəmli PIN alan işçi kioskda HEÇ VAXT giriş edə bilmirdi. Oxu uğursuz olsa
        // `PinPolicy.Default` qalır — pad açılmamış qalmaqdansa defolt aralıqla işləsin.
        try
        {
            var limits = _sp.GetService<KompasOS.Core.Domain.Policies.ISystemLimits>();
            if (limits is not null && _session is null)
            {
                var tenantId = (await _config.LoadAsync().ConfigureAwait(true))?.TenantId;
                if (tenantId is Guid tid)
                    _pinPadVm.Policy = await KompasOS.Core.Domain.Auth.PinPolicy
                        .LoadAsync(limits, TenantScope.Create(tid)).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "KIOSK_PIN_POLICY_LOAD_FAILED — defolt uzunluq aralığı işlədilir.");
        }
        // `async (_, pin) => await …` YOX — o, `async void`-dir və tutulmamış istisna
        // terminalı çökdürərdi (K-10).
        _pinPadVm.PinCompleted += (_, pin) => RunGuarded(() => OnPinCompletedAsync(pin), "KIOSK_PIN");
        CurrentSurface = CreatePinPadSurface(_pinPadVm);
    }

    /// <summary>
    /// Kiosk AÇIQ sessiyanın içindən başladılıbsa — həmin işçinin kimliyi.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> kiosk kimliyi YALNIZ PIN-ə görə tapır (paylaşılan terminal
    /// məntiqi) və kimin login etdiyinə ÜMUMİYYƏTLƏ baxmırdı. Canlı bazada ölçüldü:
    /// CEO hesabının (<c>m.dev</c>) kiosk PIN-i YOXDUR, HR hesabının (<c>r.adm</c>) var.
    /// Nəticədə CEO «Kiosk-ı başlat» edib PIN yazanda yeganə uyğun gələ bilən namizəd
    /// HR sətri olurdu və sessiya BAŞQA adamın adına açılırdı — davamiyyət, fasilə və
    /// cərimə həmin şəxsə yazılırdı.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə bloklayır, sükutla qəbul etmir:</b> kimlik dəyişməsi maliyyə nəticəsi olan
    /// yazılara (davamiyyət, cərimə) gedir. Fail-closed: uyğunsuzluq halında sessiya
    /// AÇILMIR və səbəb ekranda deyilir.
    /// </para>
    ///
    /// <para>
    /// <c>null</c> = xüsusi terminal rejimi (<c>--kiosk</c>): heç kim login etməyib,
    /// kimlik doğrudan da PIN-lə müəyyən olunur. Bu, paylaşılan kassa terminalının
    /// normal iş rejimidir və dəyişmir.
    /// </para>
    /// </summary>
    public Guid? ExpectedEmployeeId { get; set; }

    /// <summary>
    /// PIN tamamlandı. <b>Tam guard-lıdır (K-10):</b> config oxunuşu, autentifikasiya və
    /// davamiyyət yazısı — üçü də şəbəkədən asılıdır və üçü də istisna ata bilər.
    /// </summary>
    private async Task OnPinCompletedAsync(string pin)
    {
        KioskAuthResult r;
        Guid tenantId;
        string? deviceUuid;
        string pepper;
        try
        {
            var cfg = await _config.LoadAsync().ConfigureAwait(true);
            if (cfg?.TenantId is not Guid loadedTenantId)
            {
                _pinPadVm?.ShowError("TenantId konfiqurasiyada yoxdur.");
                return;
            }

            tenantId = loadedTenantId;
            deviceUuid = cfg.DeviceUuid;
            pepper = cfg.HashPepper ?? string.Empty;
            // StoreId gələcəkdə config-də KioskStoreId sahəsi olacaq (Wave 16); hazırda null
            // → tenant-in bütün mağazaları üçün candidate axtarılır (single-store deployment).
            r = await _pinAuth.AuthenticateAsync(tenantId, storeId: null, pin).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Şəbəkə/DB düşüb. FAIL-CLOSED: sessiya AÇILMIR, işçi səbəbi ekranda görür.
            _log.LogError(ex, "KIOSK_PIN_AUTH_FAILED — PIN doğrulanmadı");
            _pinPadVm?.ShowError("Sistem xətası — PIN yoxlanmadı. Bir azdan yenidən cəhd edin.");
            return;
        }

        // KİMLİK QAPISI — bax `ExpectedEmployeeId`. Açıq sessiyanın içindən açılan kiosk
        // yalnız HƏMİN adamı buraxır; başqasının PIN-i sessiyanı onun adına açmır.
        if (r.Outcome == KioskAuthOutcome.Success
            && ExpectedEmployeeId is Guid expected
            && r.EmployeeId is Guid actual
            && actual != expected)
        {
            _log.LogWarning(
                "KIOSK_IDENTITY_MISMATCH expected={Expected} actual={Actual} — "
                + "açıq sessiyanın sahibindən fərqli işçi PIN-i daxil edildi, giriş rədd edildi.",
                expected, actual);
            _pinPadVm?.ShowError(
                "Bu PIN başqa işçiyə aiddir. Açıq sessiyada yalnız öz PIN-inizi daxil edə "
                + "bilərsiniz. PIN-iniz yoxdursa, HR-dan təyin etməsini xahiş edin.");
            return;
        }

        switch (r.Outcome)
        {
            case KioskAuthOutcome.Success:
                ActiveSession session;
                await _sessionGate.WaitAsync().ConfigureAwait(true);
                try
                {
                    session = new ActiveSession(
                        EmployeeId: r.EmployeeId!.Value,
                        TenantId: r.TenantId!.Value,
                        StoreId: r.StoreId,
                        FullName: r.FullName ?? "—",
                        PositionName: r.PositionName ?? "—",
                        StoreLabel: ShortDeviceLabel(deviceUuid) ?? "Kiosk Terminal",
                        Role: r.Role);
                    _session = session;
                    // BreakDialog verify üçün Argon2 hash yaddaşa saxla (plaintext PIN yox)
                    _sessionPinHashForBreak = Isopoh.Cryptography.Argon2.Argon2.Hash(
                        pin + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                        type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing);
                    _sessionPinPepper = pepper;
                }
                finally { _sessionGate.Release(); }

                // Sessiya audit yazısı uğursuz olsa da işçi İÇƏRİ BURAXILIR: PIN doğrudur
                // və onu qapıda saxlamaq audit boşluğunu bağlamır. Səbəb ana ekranda görünür.
                var logFailure = await TryLogAttendanceAsync(new AttendanceEvent(
                    session.TenantId, session.EmployeeId, session.StoreId,
                    AttendanceEventType.SessionStart, DateTimeOffset.UtcNow,
                    DeviceUuid: deviceUuid));

                // ─────────────────────────────────────────────────────────────────────
                // SƏHƏR CHECK-IN (STEP A/B) — `attendance_records` sətrinin AÇILDIĞI yer.
                //
                // NİYƏ MƏHZ BURADA: `MorningCheckInUseCase` PIN tələb edir (STEP B: PIN +
                // Face gate), PIN isə YALNIZ bu anda əlimizdədir. «İşə başladım» düyməsinə
                // bağlasaydıq işçidən 5 saniyə ərzində PIN-i İKİNCİ dəfə istəməli olardıq.
                //
                // NƏ SINMIŞDI: use-case yazılmışdı, DI-da qeydiyyatdaydı, lakin PRODUKSİYADA
                // ÇAĞIRANI YOX İDİ. Yəni `attendance_records` C# tərəfdən heç vaxt dolmurdu:
                // gecikmə hesablanmırdı, işə gecikmə cəriməsi (`FineSource.AutoLateArrival`,
                // `001-late-arrival-fine.sql`) ölü kod idi, operatorun təsdiq növbəsi isə
                // həmişə boş görünürdü. Kiosk yalnız `attendance_events` yazırdı — o isə
                // hadisə lentidir, təsdiq axını deyil.
                //
                // GİRİŞİ BLOKLAMIR: PIN doğrudur, işçi içəri buraxılır. Nasazlıq ana ekranda
                // görünür — audit yazısı ilə eyni prinsip (yuxarıdakı şərhə bax).
                var checkInFailure = await TryStartMorningCheckInAsync(session, pin).ConfigureAwait(true);

                ShowHome();
                var homeNotice = logFailure ?? checkInFailure;
                if (homeNotice is not null && _homeVm is not null)
                    _homeVm.FinesStatus = "Giriş qeydə alınmadı: " + homeNotice;
                break;

            case KioskAuthOutcome.InvalidPin:
                _pinPadVm?.ShowInvalidPin();
                break;
            case KioskAuthOutcome.TerminalLocked:
                _pinPadVm?.ShowLocked((int)(r.LockoutRemaining?.TotalMinutes ?? 15));
                break;
            case KioskAuthOutcome.AccountLocked:
                _pinPadVm?.ShowError(r.DiagnosticMessage ?? "Hesab kilidlənib.");
                break;
            case KioskAuthOutcome.InternalError:
                _pinPadVm?.ShowError(r.DiagnosticMessage ?? "Sistem xətası.");
                break;
        }
    }

    // ─────────────────────────── çökmə qapıları ───────────────────────────

    /// <summary>
    /// Terminal etiketi. <c>uuid[..8]</c> idi — 8 simvoldan qısa (və ya boş) cihaz UUID-i
    /// olan quraşdırmada PIN ekranının özü açılmadan çökürdü.
    /// </summary>
    private static string? ShortDeviceLabel(string? deviceUuid) =>
        string.IsNullOrEmpty(deviceUuid) ? null
        : deviceUuid.Length <= 8 ? deviceUuid
        : deviceUuid[..8];

    /// <summary>
    /// Hadisə handler-lərinin YEGANƏ giriş nöqtəsi: əməliyyatı «atəşlə-unut» başladır,
    /// lakin <b>heç bir istisna sızdırmır</b>. <c>async void</c> naxışının əvəzidir —
    /// orada tutulmamış istisna <c>App.xaml.cs</c>-ə çıxır və prosesi öldürür.
    /// </summary>
    private void RunGuarded(Func<Task> operation, string tag) => _ = RunGuardedAsync(operation, tag);

    private async Task RunGuardedAsync(Func<Task> operation, string tag)
    {
        try
        {
            await operation().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Bura yalnız daxili guard-lardan KƏNAR hal düşür. Terminal işləməyə davam edir.
            _log.LogCritical(ex, "KIOSK_UNHANDLED {Tag} — terminal çökmədən davam edir", tag);
            ShowFatalNotice(ex);
        }
    }

    /// <summary>Gözlənilməz xətanı işçinin GÖRDÜYÜ ekrana yazır — yalnız log kifayət deyil.</summary>
    private void ShowFatalNotice(Exception ex)
    {
        var text = UserFacingError.Describe(ex, "Sistem xətası baş verdi — rəhbərə bildirin");
        if (_homeVm is not null) _homeVm.FinesStatus = text;
        else _pinPadVm?.ShowError(text);
    }

    /// <summary>
    /// Davamiyyət hadisəsini yazır. <c>null</c> = uğur; əks halda istifadəçiyə göstəriləcək
    /// səbəb. <b>Axını dayandırmır:</b> fasilə/giriş fiziki hadisədir və onu qeydə ala
    /// bilməmək faktı dəyişmir — lakin SÜKUTLA da udulmur (bax
    /// <c>PostgresAttendanceEventLogger</c>: connectivity xətası offline buferə düşür,
    /// qalan xətalar isə qəsdən yuxarı atılır ki, çağıran istifadəçini xəbərdar etsin).
    /// </summary>
    private async Task<string?> TryLogAttendanceAsync(AttendanceEvent evt)
    {
        try
        {
            await _attendance.LogAsync(evt).ConfigureAwait(true);
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_ATTENDANCE_LOG_FAILED {Type} emp={Emp}", evt.Type, evt.EmployeeId);
            return UserFacingError.Describe(ex);
        }
    }

    /// <summary>
    /// STEP A/B — günün <c>attendance_records</c> sətrini açır (operator təsdiqini gözləyən).
    ///
    /// <para>
    /// <b>Use-case DI-dan LAZY götürülür</b> (konstruktor parametri kimi deyil): bu sinfin
    /// konstruktoru test qoşmaları tərəfindən birbaşa çağırılır və yeni məcburi asılılıq
    /// onların hamısını sındırardı. Sinif onsuz da <c>_sp</c> ilə səthlərini bu cür qurur.
    /// </para>
    ///
    /// <para>
    /// <b>Mağazasız işçi üçün ATLANIR:</b> <c>attendance_records.store_id</c> NOT NULL-dur və
    /// <c>StoreScope</c> konkret mağaza tələb edir. Belə hal kiosk üçün konfiqurasiya
    /// səhvidir — sükutla uydurma mağaza seçmək sətri YANLIŞ filiala yazardı.
    /// </para>
    /// </summary>
    private async Task<string?> TryStartMorningCheckInAsync(ActiveSession session, string pin)
    {
        var useCase = _sp.GetService(typeof(KompasOS.Core.UseCases.MorningCheckInUseCase))
            as KompasOS.Core.UseCases.MorningCheckInUseCase;
        if (useCase is null)
        {
            _log.LogWarning("MorningCheckInUseCase qeydiyyatdan keçməyib — check-in atlandı.");
            return null;
        }

        if (session.StoreId is not Guid storeId)
        {
            _log.LogWarning(
                "KIOSK_CHECKIN_NO_STORE emp={Emp} — işçi mağazaya bağlı deyil, check-in atlandı.",
                session.EmployeeId);
            return "işçi mağazaya bağlı deyil (kompasos.employees.store_id boşdur)";
        }

        try
        {
            var tenantScope = KompasOS.Core.Domain.Auth.TenantScope.Create(session.TenantId);
            var storeScope = KompasOS.Core.Domain.Auth.StoreScope.SingleStore(tenantScope, storeId);

            var result = await useCase.StartAsync(storeScope, session.EmployeeId, storeId, pin)
                .ConfigureAwait(true);

            _log.LogInformation(
                "KIOSK_CHECKIN {Outcome} emp={Emp} attendance={Id}",
                result.Outcome, session.EmployeeId, result.AttendanceId);

            return result.Outcome switch
            {
                // Normal yol: operator təsdiqini gözləyir — bu, UĞURDUR, xəbərdarlıq deyil.
                KompasOS.Core.UseCases.CheckInOutcome.PendingOperatorApproval => null,
                KompasOS.Core.UseCases.CheckInOutcome.Verified => null,
                KompasOS.Core.UseCases.CheckInOutcome.UntrustedClock =>
                    "server vaxtı doğrulanmayıb (NTP) — gəliş qeydi açılmadı",
                KompasOS.Core.UseCases.CheckInOutcome.FaceRejected =>
                    "üz yoxlanışı keçmədi — operatorla əlaqə saxlayın",
                // PIN artıq kiosk girişində doğrulanıb; bura düşmək credential store ilə
                // authenticator arasında uyğunsuzluq deməkdir və gizlədilməməlidir.
                KompasOS.Core.UseCases.CheckInOutcome.InvalidPin => "PIN uyğunsuzluğu (daxili)",
                KompasOS.Core.UseCases.CheckInOutcome.PinLocked => "hesab müvəqqəti kilidlidir",
                _ => null,
            };
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_CHECKIN_FAILED emp={Emp}", session.EmployeeId);
            return UserFacingError.Describe(ex);
        }
    }

    /// <summary>
    /// İşçi ana ekranını qurur və 8 kartı REAL məlumatla doldurur.
    /// <para>
    /// <b>Placeholder data ARTIQ İSTİFADƏ OLUNMUR</b> (Task #221 mərhələ 4): əvvəl
    /// <c>LoadPlaceholderData()</c> hər işçiyə eyni uydurma «1 cərimə · 25 ₼» göstərirdi.
    /// İndi <see cref="EmployeeHomeDataLoader"/> hər kartı öz mənbəyindən yükləyir; mənbəsi
    /// olmayan kart boş qalır və səbəbi yazılır. Uydurma versiya
    /// <c>EmployeeHomeViewModel.LoadDesignPreviewData()</c> adı ilə YALNIZ dizayn önbaxışı
    /// üçün qalır və buradan çağırılmır.
    /// </para>
    /// <para>
    /// Yükləmə <b>gözlənilmir</b>: ekran dərhal görünür (boş kartlarla), məlumat gəldikcə
    /// dispatcher üzərindən dolur. Beləliklə şəbəkə gecikməsi PIN-dən sonrakı keçidi
    /// dondurmur — kioskda donmuş ekran istifadəçi üçün çökmüş proqramdan fərqlənmir.
    /// </para>
    /// </summary>
    private void ShowHome()
    {
        // `_session` snapshot-u BURADA götürülür: `LoadHomeAsync` fon işidir və o vaxta
        // qədər işçi çıxış edib `_session`-u null edə bilər (yarış). Snapshot ilə yükləmə
        // həmişə BAŞLADIĞI sessiyanın kimliyi ilə işləyir.
        var session = _session;

        _homeVm = new EmployeeHomeViewModel
        {
            EmployeeName = session?.FullName ?? "—",
            PositionName = session?.PositionName ?? "—",
            StoreName = session?.StoreLabel ?? "—",
            DateLabel = DateTime.Now.ToString("dd MMM yyyy · HH:mm"),
        };
        // `async (_, _) =>` YOX — bax K-11: guard-sız `async void` fasilə/çıxış axınında
        // DB xətası ilə terminalı çökdürürdü.
        _homeVm.BreakRequested += (_, _) => RunGuarded(OnBreakAsync, "KIOSK_BREAK");
        _homeVm.LogoutRequested += (_, _) => RunGuarded(OnLogoutAsync, "KIOSK_LOGOUT");
        CurrentSurface = CreateHomeSurface(_homeVm);

        if (session is null) return;
        // Fire-and-forget, LAKİN «unudulmuş» deyil: `LoadHomeAsync` özü tam try/catch-lidir
        // və heç vaxt istisna sızdırmır — `async void` event handler-i çökdürən naxış
        // burada QƏSDƏN təkrarlanmır.
        _ = LoadHomeAsync(_homeVm, session);
    }

    private async Task LoadHomeAsync(EmployeeHomeViewModel vm, ActiveSession session)
    {
        try
        {
            var loader = _sp.GetService<EmployeeHomeDataLoader>();
            if (loader is null)
            {
                _log.LogError("KIOSK_HOME_LOADER_MISSING — EmployeeHomeDataLoader DI-də yoxdur.");
                return;
            }

            var ctx = new KioskHomeContext(
                // Scope PIN doğrulamasından gələn HƏQİQİ tenant-dır — uydurma scope qurulmur.
                TenantScope.Create(session.TenantId),
                session.EmployeeId,
                session.StoreId,
                EarnsSalesPoints: KompasOS.Core.Domain.SalesPoints.SalesPointsEligibility.Applies(session.Role));

            // K-17: ekran indi yalnız OXUMUR, həm də YAZIR (məzuniyyət sorğusu, açıq növbə
            // götürmə/buraxma, tapşırıq sübutu). Əməliyyat körpüsü loader ilə EYNİ naxışla
            // ötürülür. Servis DI-də yoxdursa `Actions` null qalır və VM bunu istifadəçiyə
            // AÇIQ deyir — heç nə etməyən düymə qoymuruq.
            vm.Context = ctx;
            vm.Actions = _sp.GetService<KompasOS.UI.Services.Kiosk.IEmployeeSelfServiceActions>();
            // Əməliyyatdan sonra kartlar təzələnir: işçi «götürdüm» deyib köhnə siyahıya
            // baxmamalıdır.
            vm.ReloadRequested = () => LoadHomeAsync(vm, session);

            if (vm.Actions is null)
                _log.LogWarning("KIOSK_HOME_ACTIONS_MISSING — self-service əmrləri işləməyəcək.");

            await loader.LoadAsync(vm, ctx).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Loader hər kartı ayrıca tutur; bura yalnız kontekst qurulmasının özü uğursuz
            // olanda düşür (məs. TenantId boşdur). Sükutla udulmur — log + görünən mətn.
            _log.LogError(ex, "KIOSK_HOME_LOAD_FAILED emp={Emp}", session.EmployeeId);
            vm.FinesStatus = UserFacingError.Describe(ex, "Məlumatlar yüklənmədi");
        }
    }

    /// <summary>
    /// Break axını: BreakStart PIN → BreakStart audit → Lock overlay (məcburi retry) →
    /// BreakEnd audit → home bərpa. `_session`-a paralel toxunmalar `_sessionGate` ilə seriyalaşdırılır.
    /// </summary>
    private async Task OnBreakAsync()
    {
        await _sessionGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_session is null) return;

            if (!ShowPinPrompt(
                    BreakPinDialogMode.BreakStart,
                    "Fasiləyə çıxış",
                    "Təsdiqləmək üçün PIN daxil edin",
                    true))
                return;

            var startNotice = await TryLogAttendanceAsync(new AttendanceEvent(
                _session.TenantId, _session.EmployeeId, _session.StoreId,
                AttendanceEventType.BreakStart, DateTimeOffset.UtcNow));

            // ─────────────────────────────────────────────────────────────────────
            // ADDIM 1 — «İcazə İstəyirəm» (3 addımlı axının başlanğıcı).
            //
            // ƏVVƏL BU YOX İDİ: fasilə yalnız `AttendanceEvent` kimi qeyd olunurdu və
            // `LeaveRequest` HEÇ VAXT yaradılmırdı. Nəticədə gecikmə cəriməsi
            // (`AUTO_DELAY`) real istifadəçi tərəfindən yaradıla bilmirdi — domen,
            // saqa və cərimə siyasəti hazır olsa da onları işə salan yol yox idi.
            //
            // Davamiyyət hadisəsi SAXLANILIR: o, xam jurnaldır (kim nə vaxt çıxdı);
            // icazə sorğusu isə təsdiq + cərimə axınıdır. İkisi fərqli məqsədə xidmət edir.
            //
            // İcazə sorğusu uğursuz olarsa fasilə BLOKLANMIR — işçi onsuz da fiziki
            // olaraq çıxır; bloklamaq onu kioskda qıfılda saxlayardı. Səbəb loglanır və
            // kilid ekranında GÖRÜNÜR (sükutla udulmur).
            // ─────────────────────────────────────────────────────────────────────
            var (leaveNotice, openedLeave) = await TryOpenLeaveAsync(_session);
            if (startNotice is not null)
                leaveNotice += "\n\nFasilənin başlanğıcı qeydə alınmadı: " + startNotice;

            // Geri sayım — «Şəxsi kabinet» fasilə ekranı ilə eyni qayda (sahibin tələbi,
            // 2026-09-26). İcazə açılmayıbsa (soyuma, saat) sayğac göstərilmir: başlanğıc
            // və güzəşt bəlli deyil, uydurma rəqəm göstərmək olmaz.
            CurrentBreakCountdown = openedLeave is null
                ? null
                : new BreakCountdown(openedLeave.RequestedTime, openedLeave.AllowanceMinutes,
                    await ServerClockOffsetAsync());

            // Lock overlay — Alt+F4 və s. bağlansa da retry loop işə salır (senior #2 fix).
            // Təkrar SƏRHƏDLİDİR: `while(true)` dialoq dərhal bağlananda terminalı
            // 100% CPU-da dondururdu (K-11).
            var returned = false;
            for (var attempt = 1; attempt <= MaxBreakEndPromptAttempts; attempt++)
            {
                if (ShowPinPrompt(
                        BreakPinDialogMode.BreakEnd,
                        "İşə qayıt",
                        $"{_session.FullName} — fasilə bitdi. PIN ilə davam et." + leaveNotice,
                        false))
                {
                    returned = true;
                    break;
                }

                _log.LogWarning(
                    "KIOSK_BREAKEND_DIALOG_ABORTED emp={Emp} cəhd={Attempt}/{Max} — retry",
                    _session.EmployeeId, attempt, MaxBreakEndPromptAttempts);
                // Nəfəs: döngü UI mesaj növbəsini boğmasın.
                await Task.Delay(BreakEndRetryDelay).ConfigureAwait(true);
            }

            if (!returned)
            {
                // Kilid ekranı təkrar-təkrar açıla bilmədi. UYDURMA qayıdış YAZMIRIQ —
                // işçi qayıdışı təsdiqləməyib. Fasilə AÇIQ qalır və kamera operatorunun
                // növbəsində görünür; səbəb ekranda yazılır.
                _log.LogCritical(
                    "KIOSK_BREAKEND_GIVEUP emp={Emp} — {Max} cəhddən sonra kilid ekranı açılmadı",
                    _session.EmployeeId, MaxBreakEndPromptAttempts);
                if (_homeVm is not null)
                    _homeVm.FinesStatus =
                        "Qayıdış təsdiqlənmədi — fasilə açıq qaldı. Kamera operatoruna bildirin.";
                return;
            }

            var endNotice = await TryLogAttendanceAsync(new AttendanceEvent(
                _session.TenantId, _session.EmployeeId, _session.StoreId,
                AttendanceEventType.BreakEnd, DateTimeOffset.UtcNow));
            if (endNotice is not null && _homeVm is not null)
                _homeVm.FinesStatus = "Fasilənin bitməsi qeydə alınmadı: " + endNotice;

            // ADDIM 2 — «Qayıtdım». Bundan sonra sətir kamera operatorunun TƏSDİQ
            // NÖVBƏSİNƏ düşür (🟡) və 3-cü addım orada tamamlanır. İşçi burada bitirir.
            await TryClaimReturnAsync(_session);
        }
        catch (Exception ex)
        {
            // K-11: `finally` var idi, `catch` YOX idi — DB xətası terminalı çökdürürdü.
            _log.LogError(ex, "KIOSK_BREAK_FAILED emp={Emp}", _session?.EmployeeId);
            if (_homeVm is not null)
                _homeVm.FinesStatus = UserFacingError.Describe(ex, "Fasilə axını tamamlanmadı");
        }
        finally
        {
            CurrentBreakCountdown = null;
            _sessionGate.Release();
        }
    }

    /// <summary>
    /// Server − yerli saat fərqi, yalnız geri sayımın GÖRÜNTÜSÜ üçün. Oxunmasa sıfır —
    /// qərarlar (qayıdış anı, cərimə) onsuz da server vaxtı ilə möhürlənir.
    /// </summary>
    private async Task<TimeSpan> ServerClockOffsetAsync()
    {
        try
        {
            var clock = _sp.GetService<KompasOS.Core.UseCases.IServerClock>();
            if (clock is null) return TimeSpan.Zero;
            var (now, _) = await clock.NowAsync().ConfigureAwait(true);
            return now.ToUniversalTime() - DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "KIOSK_SERVER_OFFSET_FAILED");
            return TimeSpan.Zero;
        }
    }

    /// <summary>
    /// ADDIM 1 — icazə növünü seçdirir və <c>OpenLeaveAsync</c> çağırır.
    /// Kilid ekranında göstəriləcək əlavə mətni və AÇILMIŞ icazə sətrini qaytarır — sətir
    /// qayıdış kilidinin geri sayımı üçündür (açılmayıbsa <c>null</c>).
    ///
    /// <para>
    /// <b>Niyə istisna atmır:</b> fasilə fiziki hadisədir — işçi onsuz da çıxır. İcazə
    /// sorğusu yaradıla bilməsə onu kioskda qıfılda saxlamaq problemi HƏLL ETMİR, yalnız
    /// artırır. Ona görə səbəb loglanır və kilid ekranında GÖRÜNÜR; sükutla udulmur.
    /// </para>
    /// </summary>
    private async Task<(string Notice, KompasOS.Core.Domain.Leaves.LeaveRequest? Leave)> TryOpenLeaveAsync(
        ActiveSession session)
    {
        var leaves = _sp.GetService<KompasOS.Core.Application.Leaves.LeaveVerificationUseCase>();
        if (leaves is null)
        {
            _log.LogError("KIOSK_LEAVE_USECASE_MISSING — LeaveVerificationUseCase DI-də yoxdur.");
            return ("\n\n⚠️ İcazə sorğusu yaradılmadı (sistem konfiqurasiyası) — rəhbərə bildirin.", null);
        }

        // Mağaza MƏCBURİDİR: icazə sorğusu mağaza sərhədinə bağlıdır (StoreScope assertion)
        // və cərimə hansı mağazaya yazılacağını bilməlidir. `store_id` NULL olan sessiya
        // üçün sorğu YARADILMIR — sükutla `Guid.Empty` ilə yazmaq cəriməni sahibsiz qoyardı.
        if (session.StoreId is not Guid storeId)
        {
            _log.LogError("KIOSK_LEAVE_NO_STORE emp={Emp} — sessiyada store_id yoxdur.", session.EmployeeId);
            return ("\n\nIcaze sorgusu yaradilmadi: sessiyada magaza teyin edilmeyib. Rehbere bildirin.", null);
        }

        try
        {
            var (typeId, allowance, label) = await PickLeaveTypeAsync(session);

            var opened = await leaves.OpenLeaveAsync(
                session.TenantId, session.EmployeeId, storeId,
                employeeIsInStore: true,
                leaveTypeId: typeId);

            // Güzəşt SERVER tərəfdən həll olunur (anti-fraud) — ekranda görünən rəqəm də
            // faktiki yazılan dəyər olmalıdır, PickLeaveTypeAsync-in təxmini yox.
            allowance = opened.Request?.AllowanceMinutes ?? allowance;

            var notice = opened.Outcome switch
            {
                // Hədd aşılması BLOKLAMIR (SPEC) — sətir yaradılır, xəbərdarlıq GÖRÜNÜR.
                LeaveVerificationOutcome.Ok =>
                    $"\n\n«{label}» icazəsi açıldı ({allowance} dəq). Qayıdanda PIN daxil edin."
                    + (opened.Warning switch
                    {
                        LeaveQuotaWarning.BreakLimitExceeded =>
                            "\n⚠️ Bu gün üçün fasilə sayı həddi aşıldı — rəhbərinizə bildirilir.",
                        LeaveQuotaWarning.MonthlyLimitExceeded =>
                            "\n⚠️ Aylıq icazə həddiniz aşıldı — rəhbərinizə bildirilir.",
                        _ => string.Empty,
                    }),

                // Açıq icazə varsa bu, SƏHV deyil: işçi əvvəlki fasiləni bağlamayıb.
                // Axın davam edir və qayıdış həmin sətri bağlayacaq.
                LeaveVerificationOutcome.AlreadyOpen =>
                    "\n\nƏvvəlki icazəniz hələ açıqdır — qayıdış onu bağlayacaq.",

                LeaveVerificationOutcome.NotInStore =>
                    "\n\n⚠️ Sistem sizi mağazada görmür — icazə sorğusu yaradılmadı. Rəhbərə bildirin.",

                LeaveVerificationOutcome.UntrustedClock =>
                    "\n\n⚠️ Server saatı təsdiqlənməyib — icazə sorğusu yaradılmadı. Gecikmə hesablana bilməz.",

                // Soyuma qapısı. Fasilə FİZİKİ olaraq onsuz da başlayıb (işçi PIN verib),
                // ona görə axın burada dayandırılmır — icazə sətri yaradılmır və səbəb
                // kilid ekranında həm rəqəmlə, həm BLOKLAYAN QAYDANIN adı ilə görünür
                // (hər fasilə növünün öz soyuması var).
                LeaveVerificationOutcome.CooldownActive =>
                    $"\n\n⚠️ {CooldownRuleLabel(opened.CooldownRule)} ən azı "
                    + $"{opened.CooldownRemainingMinutes} dəqiqə ara olmalıdır — "
                    + "icazə sətri yaradılmadı. Rəhbərinizə bildirin.",

                _ => $"\n\n⚠️ İcazə sorğusu yaradılmadı ({opened.Outcome}).",
            };

            // `AlreadyOpen` da sayğac alır: qayıdış MƏHZ həmin açıq sətri bağlayacaq.
            var leave = opened.Outcome is LeaveVerificationOutcome.Ok or LeaveVerificationOutcome.AlreadyOpen
                ? opened.Request
                : null;
            return (notice, leave);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_LEAVE_OPEN_FAILED emp={Emp}", session.EmployeeId);
            return (UserFacingError.Describe(ex, "\n\n⚠️ İcazə sorğusu yaradılmadı"), null);
        }
    }

    /// <summary>
    /// Bloklayan soyuma qaydasının işçiyə görünən adı. <c>None</c> növ DEYİL — ümumi
    /// qaydadır (bütün icazələr arasındakı döşəmə); <c>BreakKindExtensions.LabelAz</c>
    /// onu sadəcə «İcazə» kimi verərdi və işçi hansı qaydanın işlədiyini ayırd edə
    /// bilməzdi.
    /// </summary>
    private static string CooldownRuleLabel(KompasOS.Core.Domain.Leaves.BreakKind rule) => rule switch
    {
        KompasOS.Core.Domain.Leaves.BreakKind.Lunch => "İki nahar fasiləsi arasında",
        KompasOS.Core.Domain.Leaves.BreakKind.Tea => "İki çay fasiləsi arasında",
        _ => "İki icazə arasında",
    };

    /// <summary>
    /// ADDIM 2 — «Qayıtdım». Uğursuzluq işçini kioskda saxlamır (o, artıq PIN verib
    /// işə qayıdıb), lakin SÜKUTLA udulmur: log + görünən xəbərdarlıq.
    /// </summary>
    private async Task TryClaimReturnAsync(ActiveSession session)
    {
        var leaves = _sp.GetService<KompasOS.Core.Application.Leaves.LeaveVerificationUseCase>();
        if (leaves is null) return;

        try
        {
            var claimed = await leaves.ClaimReturnAsync(session.TenantId, session.EmployeeId);
            if (claimed.Outcome != LeaveVerificationOutcome.Ok)
            {
                _log.LogWarning(
                    "KIOSK_LEAVE_CLAIM_NOT_OK emp={Emp} outcome={Outcome}",
                    session.EmployeeId, claimed.Outcome);
                if (_homeVm is not null)
                    _homeVm.FinesStatus =
                        $"Qayıdış qeydə alınmadı ({claimed.Outcome}) — kamera operatoruna bildirin.";
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_LEAVE_CLAIM_FAILED emp={Emp}", session.EmployeeId);
            if (_homeVm is not null)
                _homeVm.FinesStatus = UserFacingError.Describe(ex, "Qayıdış qeydə alınmadı");
        }
    }

    /// <summary>
    /// İcazə növünü seçdirir. Kataloq boşdursa və ya oxuna bilmirsə tenant-ın nahar
    /// fasiləsi limitinə düşür — belədə axın dayanmır, lakin seçim istifadəçiyə GÖRÜNÜR.
    /// </summary>
    private async Task<(Guid? TypeId, int AllowanceMinutes, string Label)> PickLeaveTypeAsync(ActiveSession session)
    {
        var catalog = _sp.GetService<KompasOS.Core.UseCases.CatalogManagementUseCase>();
        if (catalog is not null)
        {
            try
            {
                var types = await catalog.ListLeaveTypesForSelectionAsync(session.TenantId);
                if (types.Count > 0)
                {
                    var options = types
                        .Select(t => ((Guid?)t.Id, $"{t.Name} — {t.DefaultDurationMinutes} dəq"))
                        .ToList();

                    // Ləğv YOXDUR: işçi artıq BreakStart PIN-ini verib, fasilə başlayıb —
                    // burada geri dönmək icazəsiz fasilə yaradardı.
                    var chosen = ChoiceInputWindow.Prompt(
                        "İcazə növü",
                        "Fasilənin növünü seçin — icazə müddəti buna görə hesablanır.",
                        options,
                        allowCancel: false);

                    var match = types.FirstOrDefault(t => t.Id == chosen);
                    if (match is not null)
                        return (match.Id, match.DefaultDurationMinutes, match.Name);
                }
            }
            catch (Exception ex)
            {
                // Kataloq oxunmadı — axın dayanmır, defolt limitə düşür (aşağıda).
                _log.LogWarning(ex, "KIOSK_LEAVE_TYPES_UNAVAILABLE tenant={Tenant}", session.TenantId);
            }
        }

        var limits = _sp.GetService<KompasOS.Core.Domain.Policies.ISystemLimits>();
        var minutes = 0;
        if (limits is not null)
        {
            minutes = await limits.GetIntAsync(
                TenantScope.Create(session.TenantId),
                KompasOS.Core.Domain.Policies.SystemLimitKey.LunchBreakDurationMinutes);
        }
        return (null, minutes, "Fasilə");
    }

    /// <summary>
    /// Çıxış axını. <b>Sessiya HƏR HALDA bağlanır:</b> audit yazısı düşsə belə işçini
    /// açıq sessiyada saxlamaq daha pisdir (növbəti adam onun adı ilə işləyərdi).
    /// Yazılmayan hadisə loglanır və növbəti işçinin PIN ekranında görünür.
    /// </summary>
    private async Task OnLogoutAsync()
    {
        string? notice = null;
        await _sessionGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_session is null) return;

            if (!ShowPinPrompt(
                    BreakPinDialogMode.Logout,
                    "Çıxış",
                    "İş gününü bitirmək üçün PIN daxil edin",
                    true))
                return;

            notice = await TryLogAttendanceAsync(new AttendanceEvent(
                _session.TenantId, _session.EmployeeId, _session.StoreId,
                AttendanceEventType.SessionEnd, DateTimeOffset.UtcNow));

            _session = null;
            _sessionPinHashForBreak = null;
            _sessionPinPepper = string.Empty;
            _homeVm = null;
        }
        catch (Exception ex)
        {
            // K-11: guard-sız idi. Sessiya buraxılır — yarımçıq vəziyyətdə qalmaq
            // növbəti işçinin başqasının adı ilə işləməsi deməkdir.
            _log.LogError(ex, "KIOSK_LOGOUT_FAILED emp={Emp}", _session?.EmployeeId);
            notice = UserFacingError.Describe(ex);
            _session = null;
            _sessionPinHashForBreak = null;
            _sessionPinPepper = string.Empty;
            _homeVm = null;
        }
        finally { _sessionGate.Release(); }

        await StartOnPinPadAsync().ConfigureAwait(true);
        if (notice is not null)
            _pinPadVm?.ShowError("Çıxış qeydə alınmadı: " + notice);
    }

    /// <summary>BreakDialog verify callback — Argon2 verify saxlanmış hash ilə.</summary>
    private bool VerifySessionPin(string pin)
    {
        var hash = _sessionPinHashForBreak;
        if (hash is null) return false;
        try { return Isopoh.Cryptography.Argon2.Argon2.Verify(hash, pin + _sessionPinPepper); }
        catch (Exception ex)
        {
            // Səssiz `catch { return false; }` idi (UI#28): hash formatı pozulanda işçi
            // «PIN səhvdir» görürdü və səbəb heç yerdə qalmırdı.
            _log.LogError(ex, "KIOSK_PIN_VERIFY_FAILED — saxlanmış hash oxunmadı");
            return false;
        }
    }

    [RelayCommand]
    private void ExitKiosk() => ExitRequested?.Invoke(this, EventArgs.Empty);

    /// <param name="Role">PIN-in sahibinin rolu — «Xallar» kartı yalnız satış edənlərə göstərilir.</param>
    private sealed record ActiveSession(
        Guid EmployeeId, Guid TenantId, Guid? StoreId,
        string FullName, string PositionName, string StoreLabel,
        SystemRole Role);
}
