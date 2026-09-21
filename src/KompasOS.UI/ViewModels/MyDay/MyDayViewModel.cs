using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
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
/// <b>Kiosk qabığından fərqi — pəncərə KİLİDLƏNMİR.</b> Ortaq terminalda fasilə boyu
/// ekranı qıfıllamaq məntiqlidir (kassaya başqası oturmasın). Şəxsi iş kompüterində
/// eyni davranış zərərlidir: işçi 1C-yə keçə bilməz. Ona görə burada iki sadə əməliyyat
/// var — «Fasiləyə çıx» və «Fasilədən qayıt».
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
        //   • «Çıxış» düyməsi hadisə atırdı, ONU TUTAN YOX İDİ → tam sükut;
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

        Home.BreakRequested += (_, _) => _ = StartBreakAsync();
        Home.LogoutRequested += (_, _) => _ = LogoutAsync();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            // Root vendor pilləsidir — onun davamiyyəti yoxdur. Boş kartlar əvəzinə
            // səbəb yazılır, çünki «heç nə yoxdur» burada yanlış cavabdır.
            StatusMessage = "Bu bölmə işçinin öz günüdür — vendor Root sessiyasında məzmunu yoxdur.";
            return;
        }

        try
        {
            IsBusy = true;
            Home.DateLabel = DateTime.Now.ToString("dd MMM yyyy · HH:mm");

            await ResolveOwnStoreAsync(scope).ConfigureAwait(true);
            await ApplyIdentityAsync(scope).ConfigureAwait(true);
            var ctx = new KioskHomeContext(scope, _actor.ActorId, OwnStoreId);

            Home.Context = ctx;
            Home.Actions = _sp.GetService<IEmployeeSelfServiceActions>();
            Home.ReloadRequested = LoadAsync;

            if (Home.Actions is null)
                _log.LogWarning("MYDAY_ACTIONS_MISSING — kart əmrləri işləməyəcək.");

            await _loader.LoadAsync(Home, ctx).ConfigureAwait(true);

            // Mağazasız rol (CEO/HR) burada şəxsi əməliyyat apara bilməz — səbəb
            // ƏVVƏLCƏDƏN deyilir, düyməni basandan sonra yox.
            StatusMessage = OwnStoreId is null
                ? "Hesabınız heç bir filiala bağlı deyil — fasilə, köçürmə və növbə "
                  + "əməliyyatları filial tələb edir. HR-dan filial təyin etməsini xahiş edin."
                : null;
        }
        catch (Exception ex)
        {
            // `LoadAsync` özü istisna atmır (hər kart öz səbəbini göstərir) — bura yalnız
            // kontekst qurulmasının xətası düşə bilər.
            _log.LogWarning(ex, "MYDAY_LOAD_FAILED emp={Emp}", _actor.ActorId);
            StatusMessage = UserFacingError.Describe(ex, "Məlumat yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// «Fasiləyə çıx» — PIN təsdiqi, davamiyyət hadisəsi və icazə sorğusu (ADDIM 1).
    ///
    /// <para>
    /// <b>İcazə sorğusu uğursuz olsa fasilə BLOKLANMIR:</b> işçi onsuz da fiziki olaraq
    /// çıxır, onu proqramda saxlamaq problemi həll etmir. Səbəb AÇIQ göstərilir —
    /// sükutla udulmur (soyuma qapısı, aylıq hədd və s. burada görünür).
    /// </para>
    /// </summary>
    [RelayCommand]
    public async Task StartBreakAsync() => await RunBreakStepAsync(isStart: true).ConfigureAwait(true);

    /// <summary>«Fasilədən qayıt» — ADDIM 2. Sətir kamera operatorunun təsdiq növbəsinə düşür.</summary>
    [RelayCommand]
    public async Task EndBreakAsync() => await RunBreakStepAsync(isStart: false).ConfigureAwait(true);

    /// <summary>
    /// «Çıxış» — sessiyanı bağlayır.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> kart <see cref="EmployeeHomeViewModel.LogoutRequested"/>
    /// hadisəsini atırdı, bu ekranda isə ona ABUNƏ OLAN YOX İDİ (kiosk qabığında vardı).
    /// Düymə basılırdı, heç nə olmurdu — nə mesaj, nə jurnal sətri.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə yalnız <c>EndAsync</c>, özü <c>SignOut</c> etmir:</b> proqramda çıxışın
    /// TƏK yolu var — <c>ISessionLifecycle.SessionEnded</c> hadisəsi (bax <c>App.xaml.cs</c>),
    /// o da aktoru təmizləyir, giriş ekranına keçir və istifadəçiyə səbəbi göstərir.
    /// Burada ikinci nüsxə yazsaydıq, hərəkətsizlik çıxışı ilə əl ilə çıxış iki fərqli
    /// yoldan gedərdi və biri gec-tez digərindən geri qalardı.
    /// </para>
    /// </summary>
    [RelayCommand]
    public async Task LogoutAsync()
    {
        var sessions = _sp.GetService<ISessionLifecycle>();
        if (sessions is null)
        {
            // Sessiya servisi yoxdursa (test qoşqusu) çıxış YENƏ baş verməlidir:
            // paylaşılan kompüterdə hesabı açıq qoymaq ən pis nəticədir.
            _actor.SignOut();
            _sp.GetService<INavigationService>()?.NavigateTo("login");
            return;
        }

        try
        {
            IsBusy = true;
            await sessions.EndAsync(SessionEndReason.UserSignOut).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Sessiya nizamlı bağlanmasa belə istifadəçi çıxarılır.
            _log.LogWarning(ex, "MYDAY_LOGOUT_FAILED emp={Emp}", _actor.ActorId);
            _actor.SignOut();
            _sp.GetService<INavigationService>()?.NavigateTo("login");
        }
        finally { IsBusy = false; }
    }

    private async Task RunBreakStepAsync(bool isStart)
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Vendor Root sessiyasında fasilə əməliyyatı yoxdur.";
            return;
        }

        var storeId = OwnStoreId;
        if (storeId is not Guid store)
        {
            // Mağaza MƏCBURİDİR: icazə sorğusu mağaza sərhədinə bağlıdır və cərimə hansı
            // mağazaya yazılacağını bilməlidir. Sahibsiz sətir yaratmaqdansa açıq imtina.
            StatusMessage = "Hesabınız heç bir filiala bağlı deyil — fasilə qeydə alına bilməz. "
                + "HR-dan filial təyin etməsini xahiş edin.";
            return;
        }

        var title = isStart ? "Fasiləyə çıxış" : "İşə qayıdış";
        var pin = SecretInputWindow.PromptPin(title, "Təsdiqləmək üçün PIN-inizi daxil edin.");
        if (pin is null) return;

        try
        {
            IsBusy = true;

            if (!await VerifyOwnPinAsync(pin).ConfigureAwait(true)) return;

            // ÜZ QAPISI — PIN-dən SONRA, əməliyyatdan ƏVVƏL.
            //
            // PIN «nə bildiyini», üz «kim olduğunu» yoxlayır. Təkcə PIN kifayət etmir:
            // paylaşılan mağaza kompüterində dörd rəqəmi yanındakı adam da görür, yəni
            // başqasının adına fasilə açmaq mümkün olardı — həmin adamın cəriməsi isə
            // VERİFİKASİYA olunmuş vaxta görə hesablanır.
            //
            // Nöqtə fərqlidir: çıxış ADDIM 1 (`Step1`), qayıdış ADDIM 2 (`Step2`) —
            // SPEC-dəki üç-pilləli icazə yoxlaması ilə eyni adlar.
            var faceRefusal = await VerifyFaceAsync(
                scope, isStart ? FaceGatePoint.Step1 : FaceGatePoint.Step2).ConfigureAwait(true);
            if (faceRefusal is not null) { StatusMessage = faceRefusal; return; }

            await _attendance.LogAsync(new AttendanceEvent(
                scope.TenantId, _actor.ActorId, store,
                isStart ? AttendanceEventType.BreakStart : AttendanceEventType.BreakEnd,
                DateTimeOffset.UtcNow)).ConfigureAwait(true);

            StatusMessage = isStart
                ? await OpenLeaveAsync(scope.TenantId, store).ConfigureAwait(true)
                : await ClaimReturnAsync(scope.TenantId).ConfigureAwait(true);

            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MYDAY_BREAK_FAILED start={Start} emp={Emp}", isStart, _actor.ActorId);
            StatusMessage = UserFacingError.Describe(ex, "Fasilə əməliyyatı tamamlanmadı");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// PIN aktorun ÖZÜNÜNKÜDÜRMÜ. Doğru PIN, lakin başqa işçinin PIN-i — RƏDD edilir:
    /// davamiyyət və cərimə yazıları həmin adamın adına düşərdi.
    /// </summary>
    private async Task<bool> VerifyOwnPinAsync(string pin)
    {
        var cfg = await _config.LoadAsync().ConfigureAwait(true);
        if (cfg?.TenantId is not Guid tenantId)
        {
            StatusMessage = "Konfiqurasiyada şirkət kimliyi yoxdur — PIN yoxlanıla bilmədi.";
            return false;
        }

        var result = await _pinAuth.AuthenticateAsync(tenantId, storeId: null, pin).ConfigureAwait(true);
        if (result.Outcome != KioskAuthOutcome.Success)
        {
            StatusMessage = result.DiagnosticMessage ?? "PIN qəbul edilmədi.";
            return false;
        }

        if (result.EmployeeId != _actor.ActorId)
        {
            _log.LogWarning(
                "MYDAY_PIN_MISMATCH session={Session} pinOwner={Owner} — rədd edildi.",
                _actor.ActorId, result.EmployeeId);
            StatusMessage = "Bu PIN başqa işçiyə aiddir — yalnız öz PIN-inizlə təsdiqləyə bilərsiniz.";
            return false;
        }

        return true;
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
    /// FAIL-CLOSED: kameranı söndürüb fasilə açmaq mümkün olmamalıdır.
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

                FaceGateOutcome.Retry =>
                    "Üz tanınmadı — kameraya düz baxın və yenidən cəhd edin.",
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

    private async Task<string> OpenLeaveAsync(Guid tenantId, Guid storeId)
    {
        var leaves = _sp.GetService<LeaveVerificationUseCase>();
        if (leaves is null) return "İcazə sorğusu yaradılmadı (sistem konfiqurasiyası).";

        var picked = await PickLeaveTypeAsync(tenantId).ConfigureAwait(true);
        if (picked is null) return "Fasilə növü seçilmədi — icazə sorğusu yaradılmadı.";

        var opened = await leaves.OpenLeaveAsync(
            tenantId, _actor.ActorId, storeId,
            employeeIsInStore: true,
            leaveTypeId: picked.Value.TypeId).ConfigureAwait(true);

        var allowance = opened.Request?.AllowanceMinutes ?? picked.Value.Minutes;

        return opened.Outcome switch
        {
            LeaveVerificationOutcome.Ok =>
                $"«{picked.Value.Label}» icazəsi açıldı ({allowance} dəq). "
                + "Qayıdanda «Fasilədən qayıt» düyməsini basın.",
            LeaveVerificationOutcome.AlreadyOpen =>
                "Əvvəlki icazəniz hələ açıqdır — qayıdış onu bağlayacaq.",
            LeaveVerificationOutcome.CooldownActive =>
                $"Soyuma müddəti: ən azı {opened.CooldownRemainingMinutes} dəqiqə ara olmalıdır — "
                + "icazə sətri yaradılmadı.",
            LeaveVerificationOutcome.UntrustedClock =>
                "Server saatı təsdiqlənməyib — icazə sorğusu yaradılmadı.",
            LeaveVerificationOutcome.NotInStore =>
                "Sistem sizi mağazada görmür — icazə sorğusu yaradılmadı.",
            _ => $"İcazə sorğusu yaradılmadı ({opened.Outcome}).",
        };
    }

    private async Task<string> ClaimReturnAsync(Guid tenantId)
    {
        var leaves = _sp.GetService<LeaveVerificationUseCase>();
        if (leaves is null) return "Qayıdış qeyd olunmadı (sistem konfiqurasiyası).";

        var claimed = await leaves.ClaimReturnAsync(tenantId, _actor.ActorId).ConfigureAwait(true);
        return claimed.Outcome == LeaveVerificationOutcome.Ok
            ? "Qayıdışınız qeyd olundu — kamera operatorunun təsdiqi gözlənilir."
            : $"Qayıdış qeyd olunmadı ({claimed.Outcome}).";
    }

    /// <summary>
    /// Fasilə növünü seçdirir. Kioskdan FƏRQLİ olaraq ləğv YOL VERİLİR: orada işçi artıq
    /// PIN verib fiziki çıxmışdı, burada isə hələ heç nə baş verməyib.
    /// </summary>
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

        var chosen = ChoiceInputWindow.Prompt(
            "Fasilə növü",
            "Fasilənin növünü seçin — icazə müddəti buna görə hesablanır.",
            types.Select(t => ((Guid?)t.Id, $"{t.Name} — {t.DefaultDurationMinutes} dəq")).ToList());
        if (chosen is null) return null;

        var match = types.FirstOrDefault(t => t.Id == chosen);
        return match is null ? null : (match.Id, match.DefaultDurationMinutes, match.Name);
    }
}
