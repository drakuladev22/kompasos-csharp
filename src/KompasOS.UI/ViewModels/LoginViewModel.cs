using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Python `AdminLoginScreen`/`AdminLoginUseCase.login()` ekvivalenti (authentication.py:282,
/// group_a_entry.py). Səhər gündəlik ilk giriş — username + parol.
/// PIN yalnız fasilə/qayıdış üçün istifadə olunur («Şəxsi kabinet» → fasilə kilidi, BreakLockWindow).
/// </summary>
public partial class LoginViewModel : ObservableObject
{
    private readonly IPasswordAuthenticator _auth;
    private readonly INavigationService _nav;
    private readonly ICurrentActorContext _actor;
    private readonly SnackbarMessageQueue? _snackbar;
    private readonly ISessionLifecycle? _sessions;
    private readonly ILogger<LoginViewModel> _log;
    private readonly IPermissionService _permissions;
    private readonly RememberedUserStore? _remembered;
    private readonly KompasOS.Infrastructure.FaceControl.FaceVerificationService? _face;
    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    /// <summary>Kamera nəzarətçisinin filial təyinatları — bax <see cref="CameraOperatorScopeAsync"/>.</summary>
    private readonly IEmployeeRepository? _employees;

    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isInvalid;

    /// <summary>Bir dəfə uğursuz cəhddən sonra saya-görüş — istifadəçi izləyə bilər.</summary>
    [ObservableProperty] private int _failedAttempts;

    /// <summary>
    /// «Yadda saxla» — YALNIZ istifadəçi adını xatırlayır.
    ///
    /// <para>
    /// Parol QƏSDƏN saxlanılmır. Mağaza kompüteri paylaşılan maşındır; orada saxlanılan
    /// parol (şifrəli olsa belə) həmin maşına çıxışı olan hər kəsə hesabı açardı. Ad isə
    /// sirr deyil — onsuz da ekranda görünür. Yəni qutucuq yazı işini azaldır,
    /// təhlükəsizlik səviyyəsini aşağı salmır.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _rememberUsername;

    /// <param name="sessions">
    /// Y-06 — uğurlu login-dən sonra SEC-011 sessiyası burada başlayır. Nullable-dir ki,
    /// mövcud testlər (login MƏNTİQİNİ yoxlayanlar) sessiya qoşqusu qurmadan işləsin;
    /// produksiyada DI onu HƏMİŞƏ verir və `ProductionRepositoryRegistrationTests`
    /// qeydiyyatın yerində qaldığını kilidləyir.
    /// </param>
    public LoginViewModel(
        IPasswordAuthenticator auth,
        INavigationService nav,
        ICurrentActorContext actor,
        ILogger<LoginViewModel> log,
        IPermissionService permissions,
        SnackbarMessageQueue? snackbar = null,
        ISessionLifecycle? sessions = null,
        RememberedUserStore? remembered = null,
        KompasOS.Infrastructure.FaceControl.FaceVerificationService? face = null,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null,
        IEmployeeRepository? employees = null)
    {
        _employees = employees;
        _auth = auth;
        _nav = nav;
        _actor = actor;
        _log = log;
        _permissions = permissions;
        _snackbar = snackbar;
        _sessions = sessions;
        // Hər ikisi NULLABLE: mövcud testlər login MƏNTİQİNİ mini-konteynerlə yoxlayır və
        // orada nə fayl sistemi, nə ONNX var. Produksiyada DI onları həmişə verir —
        // `ProductionRepositoryRegistrationTests` qeydiyyatı kilidləyir.
        _remembered = remembered;
        _face = face;
        _limits = limits;
    }

    /// <summary>UI görünəndə çağırılır — mövcud state-i təmizlə.</summary>
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        // Ad bərpa olunur, PAROL HƏMİŞƏ boşdur — bax `RememberUsername`.
        var saved = _remembered?.Read();
        Username = saved ?? string.Empty;
        RememberUsername = saved is not null;

        Password = string.Empty;
        StatusMessage = null;
        IsInvalid = false;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (string.IsNullOrWhiteSpace(Username))
        {
            StatusMessage = "İstifadəçi adını daxil edin.";
            IsInvalid = true;
            return;
        }
        if (string.IsNullOrEmpty(Password))
        {
            StatusMessage = "Parolu daxil edin.";
            IsInvalid = true;
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yoxlanılır…";
            var r = await _auth.LoginAsync(Username, Password).ConfigureAwait(true);
            switch (r.Outcome)
            {
                case PasswordLoginOutcome.Success:
                    // ⚠ SIRA: ÜZ QAPISI `ApplyAuthenticatedActorAsync`-DƏN ƏVVƏLDİR.
                    //
                    // Həmin metod `SetAuthenticatedActor` çağırır, o isə `AuthChanged`
                    // atəşləyir və shell (header + yan menyu) DƏRHAL açılır. Qapını
                    // sonra işlətsəydik, üz yoxlanarkən istifadəçi artıq proqramın
                    // içini görərdi və rədd halında ekran geri yığılardı — «login
                    // bitmədən içəri göründü» qüsuru məhz budur.
                    var faceRefusal = await VerifyFaceBeforeEntryAsync(r).ConfigureAwait(true);
                    if (faceRefusal is not null)
                    {
                        StatusMessage = faceRefusal;
                        IsInvalid = true;
                        Password = string.Empty;
                        break;
                    }

                    var actor = await ApplyAuthenticatedActorAsync(r).ConfigureAwait(true);
                    if (actor is null)
                    {
                        // Hesab konfiqurasiyası yarımçıqdır (məs. mağazaya bağlı rol üçün
                        // store_id NULL) — fail-closed: sessiya açılmır.
                        StatusMessage = "Hesab konfiqurasiyası yarımçıqdır. HR-la əlaqə saxlayın.";
                        IsInvalid = true;
                        Password = string.Empty;
                        break;
                    }
                    _log.LogInformation("Login uğurlu: {User} rol={Role}", r.Username, r.Role);
                    StatusMessage = "Uğurlu — səhifəyə keçid…";
                    Password = string.Empty;

                    // Ad YALNIZ uğurlu girişdən sonra yadda saxlanılır — səhv yazılmış adı
                    // xatırlamaq istifadəçini hər dəfə eyni səhvlə qarşılayardı.
                    if (RememberUsername) _remembered?.Save(r.Username);
                    else _remembered?.Clear();

                    // EKRAN KEÇİDİ ƏVVƏL. Aralarında I/O OLMAMALIDIR: shell artıq açıqdır,
                    // burada gözlənilən hər milisaniyə istifadəçiyə «panellər açıldı, amma
                    // login ekranı qaldı» kimi görünür (bax `StartSessionAsync` izahı).
                    RouteAfterLogin(r.Role);

                    // Sessiya SONRA — ekran artıq düzgündür, bu gözləmə görünmür.
                    await StartSessionAsync(actor).ConfigureAwait(true);
                    break;

                case PasswordLoginOutcome.InvalidCredentials:
                    FailedAttempts++;
                    StatusMessage = $"İstifadəçi adı və ya parol yanlışdır. (Cəhd {FailedAttempts})";
                    IsInvalid = true;
                    Password = string.Empty;
                    break;

                case PasswordLoginOutcome.LockedOut:
                    StatusMessage = "Hesab müvəqqəti bloklanıb — bir az sonra cəhd et.";
                    IsInvalid = true;
                    Password = string.Empty;
                    break;

                case PasswordLoginOutcome.Deactivated:
                    StatusMessage = r.DiagnosticMessage ?? "Hesab deaktiv edilib.";
                    IsInvalid = true;
                    break;

                case PasswordLoginOutcome.MustChangePassword:
                    // Əvvəl burada yalnız snackbar vardı (TODO) — yəni admin şifrəni
                    // sıfırladıqdan sonra işçi HEÇ VAXT daxil ola bilmirdi. İndi modal
                    // açılır, şifrə dəyişilir və istifadəçi avtomatik içəri buraxılır.
                    await HandleMustChangePasswordAsync().ConfigureAwait(true);
                    break;

                case PasswordLoginOutcome.Error:
                    StatusMessage = r.DiagnosticMessage ?? "Xəta baş verdi.";
                    _snackbar?.Enqueue("DB bağlantısı: hazırda offline");
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Login exception");
            StatusMessage = "Xəta baş verdi. Log-a baxın.";
            _snackbar?.Enqueue("Giriş uğursuz oldu — bağlantını yoxla və yenidən cəhd et");
            AbortHalfOpenSession();
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// YARIMÇIQ SESSİYANI GERİ ALIR.
    ///
    /// <para>
    /// <see cref="ApplyAuthenticatedActorAsync"/> <c>SetAuthenticatedActor</c> çağıran kimi
    /// <c>AuthChanged</c> atəşlənir və shell (header + yan menyu) AÇILIR. Ondan sonra atılan
    /// istisna — məsələn hədəf ekranın qurulması sınanda — <c>RouteAfterLogin</c>-i
    /// yarımçıq qoyur. Nəticə: panellər açıq, mərkəzdə isə HƏLƏ DƏ giriş formu.
    /// </para>
    /// <para>
    /// Belə hal «qismən daxil olmuş» sessiyadır və onu saxlamağın mənası yoxdur: istifadəçi
    /// nə işləyən ekran görür, nə də yenidən giriş edə bilir (forma shell-in içində ilişib
    /// qalır). Fail-closed: sessiya bağlanır, ekran təmiz giriş vəziyyətinə qayıdır.
    /// </para>
    /// <para>
    /// Yalnız HƏQİQƏTƏN yarımçıq halda işləyir — keçid baş tutubsa (marşrut artıq
    /// «login» deyil) sessiyaya TOXUNULMUR, əks halda uğurlu girişdən sonrakı yan xəta
    /// istifadəçini bayıra atardı.
    /// </para>
    /// </summary>
    private void AbortHalfOpenSession()
    {
        if (!_actor.IsAuthenticated) return;
        if (!string.Equals(_nav.CurrentRoute, "login", StringComparison.Ordinal)) return;

        _log.LogWarning(
            "LOGIN_HALF_OPEN_ABORTED actor={Actor} — autentifikasiya baş tutdu, lakin ekrana "
            + "keçid alınmadı; sessiya geri alındı.", _actor.ActorId);
        _actor.SignOut();
        IsInvalid = true;
        StatusMessage = "Giriş tamamlanmadı — yenidən cəhd edin (jurnalda səbəb var).";
    }

    /// <summary>
    /// <c>must_change_password</c> axını: modal açılır, istifadəçi yeni şifrə təyin edir,
    /// uğurlu olarsa dərhal yeni şifrə ilə avtomatik login edilir (istifadəçi ikinci dəfə
    /// yazmasın — UX). Ləğv edilərsə login ekranında qalır.
    /// </summary>
    private async Task HandleMustChangePasswordAsync()
    {
        StatusMessage = "Şifrə dəyişdirilməlidir.";

        var owner = System.Windows.Application.Current?.Windows
            .OfType<System.Windows.Window>()
            .FirstOrDefault(w => w.IsActive)
            ?? System.Windows.Application.Current?.MainWindow;

        var dialog = new Views.Shared.ChangePasswordWindow(
            _auth, Username,
            "Administrator şifrənizi sıfırlayıb. Davam etmək üçün yeni şifrə təyin edin.");
        if (owner is not null && !ReferenceEquals(owner, dialog)) dialog.Owner = owner;

        var ok = dialog.ShowDialog();
        if (ok != true || !dialog.Changed || dialog.NewPassword is null)
        {
            StatusMessage = "Şifrə dəyişdirilmədi — giriş edilmədi.";
            IsInvalid = true;
            Password = string.Empty;
            return;
        }

        _snackbar?.Enqueue("Şifrə yeniləndi.");

        // Yeni şifrə ilə avtomatik login — istifadəçi yenidən yazmasın.
        var again = await _auth.LoginAsync(Username, dialog.NewPassword).ConfigureAwait(true);
        if (again.Outcome != PasswordLoginOutcome.Success)
        {
            StatusMessage = "Şifrə yeniləndi. İndi yeni şifrə ilə daxil olun.";
            Password = string.Empty;
            return;
        }

        var actor = await ApplyAuthenticatedActorAsync(again).ConfigureAwait(true);
        if (actor is null)
        {
            StatusMessage = "Hesab konfiqurasiyası yarımçıqdır. HR-la əlaqə saxlayın.";
            IsInvalid = true;
            Password = string.Empty;
            return;
        }

        _log.LogInformation("Login uğurlu (şifrə dəyişikliyindən sonra): {User} rol={Role}",
            again.Username, again.Role);
        StatusMessage = "Uğurlu — səhifəyə keçid…";
        Password = string.Empty;

        // Adi giriş yolu ilə EYNİ sıra: əvvəl ekran, sonra sessiya. İki yolun sırası
        // fərqli olsaydı, qüsur yalnız şifrə sıfırlanmış hesablarda qayıdardı — yəni
        // nadir və izahı çətin hal kimi.
        RouteAfterLogin(again.Role);
        await StartSessionAsync(actor).ConfigureAwait(true);
    }

    /// <summary>Mağazaya bağlı olmalı olan rollar — bunlar üçün <c>store_id</c> NULL ola bilməz.</summary>
    private static bool IsStoreScopedRole(SystemRole role) =>
        role is SystemRole.Seller or SystemRole.CameraOperator or SystemRole.StoreManager;

    /// <summary>
    /// Kamera nəzarətçisinin filial əhatəsi = «Kamera Nəzarəti — Filiallar» ekranındakı TƏYİNAT dəsti.
    ///
    /// <para>
    /// <b>Nə sınmışdı (canlı QA, 2026-09-28):</b> nəzarətçi girişdə <c>SingleStore(öz filialı)</c>
    /// alırdı — təyinat ekranı yazırdı, amma heç kim oxumurdu. CEO QA Kamera-ya ikinci filial
    /// verdi («2 filiala baxır»), həmin filialın satıcısı fasilədən qayıtdı, qayıdış isə
    /// nəzarətçinin növbəsinə DÜŞMƏDİ — o filialda qayıdışı təsdiqləyəcək adam yox idi.
    /// SPEC §4 nəzarətçini çox-mağazalı təyin edir (bax <see cref="StoreScopeCategory.SingleStore"/> şərhi).
    /// </para>
    ///
    /// <para>
    /// <b>Təyinat yoxdursa və ya oxunmursa — öz filialı</b> (köhnə davranış). Heç vaxt daha GENİŞ
    /// deyil: boş filial siyahısı növbə sorğularında «bütün filiallar» deməkdir, yəni boş dəst
    /// ötürmək sükutla bütün şəbəkəni açardı.
    /// </para>
    /// </summary>
    private async Task<StoreScope> CameraOperatorScopeAsync(TenantScope tenantScope, Guid employeeId, Guid homeStoreId)
    {
        if (_employees is null) return StoreScope.SingleStore(tenantScope, homeStoreId);
        try
        {
            var employee = await _employees.GetByIdAsync(tenantScope.TenantId, employeeId).ConfigureAwait(true);
            var assigned = employee?.AssignedStoreIds;
            if (assigned is null || assigned.Count == 0)
                return StoreScope.SingleStore(tenantScope, homeStoreId);

            _log.LogInformation("CAMERA_SCOPE employee={Emp} stores={Count}", employeeId, assigned.Count);
            return StoreScope.ForStores(tenantScope, assigned);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "CAMERA_SCOPE_FALLBACK employee={Emp} — təyinat oxunmadı, yalnız öz filialı.", employeeId);
            return StoreScope.SingleStore(tenantScope, homeStoreId);
        }
    }

    /// <summary>
    /// Autentifikasiya olunmuş aktorun kimliyi — sessiya başlatmaq üçün çağırana qaytarılır.
    /// <para>
    /// Ayrıca tip lazımdır, çünki sessiya başlatma artıq BU metodun içində deyil
    /// (bax <see cref="StartSessionAsync"/> izahı), çağıran isə <c>empId</c> və
    /// <c>tenantScope</c>-u yenidən hesablamamalıdır — təkrar hesablama iki
    /// implementasiya deməkdir və biri gec-tez digərindən geri qalar.
    /// </para>
    /// </summary>
    private sealed record AuthenticatedActor(Guid EmployeeId, TenantScope Scope, SystemRole Role);

    /// <summary>
    /// Aktor kontekstini qurur. <c>null</c> qaytarırsa login rədd edilməlidir.
    /// </summary>
    private async Task<AuthenticatedActor?> ApplyAuthenticatedActorAsync(PasswordLoginResult r)
    {
        if (r.EmployeeId is not Guid empId) return null;
        var tenantScope = r.TenantId is Guid tId
            ? TenantScope.Create(tId)
            : _actor.CurrentScope;

        // TƏHLÜKƏSİZLİK FIX (fail-open → fail-closed):
        // Əvvəl `switch` qolları `when r.StoreId is Guid sid` guard-ı ilə yazılmışdı və
        // `store_id` NULL olduqda guard uğursuz olub `_ => StoreScope.AllStores(...)`
        // default qoluna düşürdü. Yəni miqrasiya artefaktı və ya əl ilə INSERT nəticəsində
        // `store_id IS NULL` olan bir Satıcı login etdikdə BÜTÜN şəbəkənin mağazalarını
        // görürdü. İndi belə hal login-i rədd edir.
        if (IsStoreScopedRole(r.Role) && r.StoreId is not Guid)
        {
            _log.LogError(
                "LOGIN_REJECTED_NO_STORE employee={Emp} role={Role} — mağazaya bağlı rol üçün store_id NULL-dur.",
                empId, r.Role);
            return null;
        }

        var storeScope = r.Role switch
        {
            SystemRole.CameraOperator when r.StoreId is Guid sid =>
                await CameraOperatorScopeAsync(tenantScope, empId, sid).ConfigureAwait(true),
            SystemRole.Seller when r.StoreId is Guid sid =>
                StoreScope.SingleStore(tenantScope, sid),
            SystemRole.StoreManager when r.StoreId is Guid sid =>
                StoreScope.ForStores(tenantScope, new[] { sid }),
            // Bura yalnız mağazaya bağlı OLMAYAN rollar (Root/Ceo/Admin/HrAdmin) düşür —
            // yuxarıdakı guard store-scoped rolları artıq kəsib.
            _ => StoreScope.AllStores(tenantScope)
        };
        // ─────────────────── K-14: FƏRDİ İCAZƏLƏRİN YÜKLƏNMƏSİ ───────────────────
        //
        // `ICurrentActorContext.SetOverrides` produksiyada HEÇ VAXT çağırılmırdı — yəni
        // fərdi `DENY` UI-da ümumiyyətlə tətbiq olunmurdu və fərdi `GRANT` görünmürdü.
        // Menyu və route qapıları yalnız rol-defoltuna görə qərar verirdi.
        //
        // FAIL-CLOSED: oxu alınmasa login RƏDD EDİLİR. Sükutla davam etmək daha pisdir —
        // istifadəçi məhz ondan GERİ ALINMIŞ bölmələri görərdi və bu, «görmək = səlahiyyət»
        // qaydasının pozuntusu olardı (CLAUDE.md). Mağaza-scope-suz rolun rədd edilməsi
        // ilə eyni məntiq.
        PermissionOverrideSet overrides;
        try
        {
            overrides = await _permissions
                .ListOverridesAsync(tenantScope, empId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "LOGIN_REJECTED_OVERRIDES_UNAVAILABLE employee={Emp} — fərdi icazələr oxunmadı.", empId);
            return null;
        }

        // ─────── HANSI İSTİFADƏÇİ HANSI BÖLMƏLƏRİ GÖRÜR — BAZADAN SORUŞULUR ───────
        //
        // Əvvəl bazis KODDAKI rol matrisi idi (`PermissionCatalog.DefaultsByRole`), yəni
        // operatorun `position_permissions`-da etdiyi dəyişiklik proqrama HEÇ VAXT çatmırdı:
        // vəzifəyə icazə əlavə etsə də, götürsə də ekranlar köhnə matrisə görə açılırdı.
        // İndi hər login-də həmin istifadəçi üçün `v_effective_permissions` oxunur — bu
        // görünüş vəzifə matrisini və fərdi override-ları onsuz da birləşdirir.
        //
        // FAIL-CLOSED, override oxusu ilə eyni səbəbdən: cavab alınmasa login rədd edilir.
        // Boş dəst isə rədd səbəbi DEYİL — «bu vəzifəyə heç nə verilməyib» legitim cavabdır
        // (rola bağlı ekranlar yenə açılır, çünki route qapısı rolu AYRICA qəbul edir).
        IReadOnlySet<Permission>? effective;
        try
        {
            effective = await _permissions
                .ListEffectiveAsync(tenantScope, empId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "LOGIN_REJECTED_PERMISSIONS_UNAVAILABLE employee={Emp} — effektiv icazələr oxunmadı.", empId);
            return null;
        }

        if (effective is not null)
            _log.LogInformation(
                "LOGIN_EFFECTIVE employee={Emp} role={Role} granted={Granted}",
                empId, r.Role, effective.Count);

        // ⚠ SIRA VACİBDİR: override-lar `SetAuthenticatedActor`-dan ƏVVƏL qurulur.
        // Həmin metod `AuthChanged` hadisəsini atəşləyir, `ShellViewModel` isə dərhal
        // menyunu YENİDƏN QURUR. Əvvəl override-lar sonra təyin olunurdu və menyu artıq
        // yalnız rol-defoltundan qurulmuş olurdu — yəni geri alınmış bölmə yenə görünürdü.
        // (Bu sıra səhvi məhz `LoginOverrideLoadingTests` tərəfindən tutuldu.)
        _actor.SetOverrides(overrides.Granted, overrides.Denied);
        _actor.SetEffectivePermissions(effective);

        // AD DA ƏVVƏLCƏDƏN — eyni sıra səbəbi ilə. `SetAuthenticatedActor` `AuthChanged`
        // atəşləyir və başlıq MƏHZ O AN qurulur; adı sonra yazsaydıq başlıq boş qalar,
        // yalnız növbəti yenilənmədə dolardı. Ad login cavabındadır, yəni əlavə sorğu
        // YOXDUR — bax `ICurrentActorContext.ActorDisplayName` (ölçülmüş gecikmə: 0.3–2.5 s).
        _actor.ActorDisplayName = r.FullName ?? string.Empty;

        _actor.SetAuthenticatedActor(empId, r.Role, tenantScope, storeScope);

        if (!overrides.IsEmpty)
            _log.LogInformation(
                "LOGIN_OVERRIDES employee={Emp} granted={Granted} denied={Denied}",
                empId, overrides.Granted.Count, overrides.Denied.Count);

        // SESSİYA BAŞLATMA BURADA DEYİL — bax `StartSessionAsync`. Bu metod
        // `SetAuthenticatedActor`-dan SONRA HEÇ BİR I/O etməməlidir.
        return new AuthenticatedActor(empId, tenantScope, r.Role);
    }

    /// <summary>
    /// Y-06 — SEC-011 sessiyası.
    ///
    /// <para>
    /// <b>⚠ SIRA (dəyişdi):</b> əvvəl bu blok <see cref="ApplyAuthenticatedActorAsync"/>-in
    /// İÇİNDƏ, <c>SetAuthenticatedActor</c> ilə <see cref="RouteAfterLogin"/> ARASINDA idi.
    /// Nəticə istifadəçinin gördüyü ən inadkar qüsur oldu:
    /// </para>
    /// <list type="number">
    ///   <item><c>SetAuthenticatedActor</c> → <c>AuthChanged</c> → shell (header + yan menyu)
    ///         DƏRHAL açılır;</item>
    ///   <item>sonra bu DB yazısı <c>await</c> edilir — Supabase pooler-i yavaş olanda
    ///         onlarla saniyə çəkir (canlı jurnalda giriş ilə növbəti sətir arasında
    ///         <b>28 saniyə</b> ölçüldü);</item>
    ///   <item><see cref="RouteAfterLogin"/> YALNIZ ondan sonra işləyir.</item>
    /// </list>
    /// <para>
    /// Yəni bütün həmin müddət ərzində panellər açıq, mərkəzdə isə HƏLƏ DƏ giriş formu
    /// görünürdü. Bu, naviqasiya qüsuru DEYİL — GÖZLƏMƏ idi; ona görə əvvəlki
    /// «marşrut qapısı» düzəlişi simptoma toxunmadı. Eyni gözləmə «əsas ekran gec açılır»
    /// şikayətinin də özüdür.
    /// </para>
    /// <para>
    /// <b>İndiki sıra:</b> autentifikasiya → shell + EKRAN KEÇİDİ → sessiya. Sessiya hələ
    /// də <c>SetAuthenticatedActor</c>-dan sonradır (<c>PersistentSessionManager</c> aktiv
    /// kirayəçini aktor kontekstindən oxuyur), lakin artıq ekranın ARXASINDADIR.
    /// </para>
    /// <para>
    /// Sessiya yaradıla bilməsə login RƏDD EDİLMİR: istifadəçi doğru kimlik göstərib.
    /// Lakin hal SÜKUTLA keçmir — əks halda «sessiyam bitmir» qüsuru heç vaxt üzə çıxmazdı.
    /// </para>
    /// </summary>
    private async Task StartSessionAsync(AuthenticatedActor actor)
    {
        if (_sessions is null) return;

        try
        {
            var profile = actor.Role == SystemRole.CameraOperator
                ? SessionProfile.CameraDashboard
                : SessionProfile.AdminPanel;
            await _sessions.StartAsync(actor.Scope.TenantId, actor.EmployeeId, profile).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "SESSION_START_FAILED employee={Emp} — müddət nəzarəti aktiv deyil.",
                actor.EmployeeId);
            _snackbar?.Enqueue("Diqqət: sessiya müddəti nəzarəti işə düşmədi (bax jurnal).");
        }
    }

    /// <summary>
    /// Girişdən sonrakı üz təsdiqi. Rədd səbəbini qaytarır; keçid halında <c>null</c>.
    ///
    /// <para>
    /// <b>Nə vaxt BURAXIR:</b>
    /// <list type="bullet">
    ///   <item><c>Allowed</c> / <c>AllowedLowConfidence</c> — üz tanındı.</item>
    ///   <item><c>NotApplicable</c> — bu işçinin üzü QEYDİYYATDAN KEÇMƏYİB. Olmayan
    ///         şeyi tələb etmək bütün köhnə hesabları proqramdan kənarda qoyardı; qapı
    ///         yalnız qeydiyyatı olanlara tətbiq olunur.</item>
    ///   <item>Servis DI-da yoxdursa (test qoşqusu) — qapı ümumiyyətlə işləmir.</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// <b>Nə vaxt RƏDD EDİR:</b> <c>Blocked</c>, <c>Locked</c>, <c>Retry</c> və əl ilə
    /// təsdiq tələb edən nəticələr. Diqqət: modellər yüklənməyibsə
    /// <c>FaceVerificationService</c> özü FAIL-CLOSED davranır və <c>Blocked</c> qaytarır —
    /// bu, qəsdəndir (bax həmin sinifdəki şərh): modelin yoxluğu «üz nəzarəti sönsün»
    /// demək deyil, sistem nasazlığıdır.
    /// </para>
    /// </summary>
    private async Task<string?> VerifyFaceBeforeEntryAsync(PasswordLoginResult r)
    {
        if (_face is null) return null;
        if (r.EmployeeId is not Guid employeeId) return null;

        // Scope `r`-dən qurulur, aktordan YOX: aktor hələ təyin olunmayıb (bax sıra
        // şərhi). `TenantId` gəlməyibsə cari scope qalır — köhnə davranış.
        var scope = r.TenantId is Guid tid ? TenantScope.Create(tid) : _actor.CurrentScope;

        try
        {
            if (!await IsLoginFaceGateEnabledAsync(scope).ConfigureAwait(true)) return null;

            var result = await _face
                .VerifyAsync(scope, employeeId, FaceGatePoint.Login)
                .ConfigureAwait(true);

            _log.LogInformation(
                "LOGIN_FACE_GATE emp={Emp} outcome={Outcome} score={Score:F3}",
                employeeId, result.Outcome, result.Score);

            return result.Outcome switch
            {
                FaceGateOutcome.Allowed or FaceGateOutcome.AllowedLowConfidence => null,
                FaceGateOutcome.NotApplicable => null,

                // Səbəb servisdəndir: «kamera görüntü vermir», «üz görünmür», «üz tanınmadı» —
                // üçünün həlli fərqlidir (bax FaceVerificationService.NoFrameReason).
                FaceGateOutcome.Retry =>
                    string.IsNullOrWhiteSpace(result.Reason)
                        ? KompasOS.Infrastructure.FaceControl.FaceVerificationService.MismatchReason
                        : result.Reason,
                FaceGateOutcome.Locked =>
                    "Üz yoxlaması müvəqqəti kilidlənib. Rəhbərinizə müraciət edin.",
                FaceGateOutcome.ManualApprovalRequired or FaceGateOutcome.DualControlRequired =>
                    "Üz yoxlaması əl ilə təsdiq tələb edir — rəhbərinizə müraciət edin.",

                _ => "Üz təsdiqi keçmədi — giriş verilmədi. "
                     + (string.IsNullOrWhiteSpace(result.Reason) ? string.Empty : result.Reason),
            };
        }
        catch (Exception ex)
        {
            // FAIL-CLOSED: üz qapısı işləmirsə giriş verilmir. Sükutla buraxmaq qapını
            // mənasız edərdi — kamera söndürüb içəri girmək kifayət olardı.
            _log.LogError(ex, "LOGIN_FACE_GATE_FAILED emp={Emp}", employeeId);
            return UserFacingError.Describe(ex, "Üz yoxlaması aparıla bilmədi — giriş verilmədi");
        }
    }

    /// <summary>
    /// Girişdə üz qapısı açıqdırmı — Root parametri <c>FACE_GATE_ON_LOGIN_ENABLED</c>.
    ///
    /// <para>
    /// <b>Niyə Root parametri, struktur zəmanət deyil:</b> üz qeydiyyatı bütün işçilər
    /// üçün tamamlanmamış ola bilər və qapını vaxtından əvvəl məcburi etmək adamları öz
    /// proqramlarından kənarda qoyardı. Həqiqi qoruma onsuz da qeydiyyatı OLAN işçiyə
    /// tətbiq olunur (CLAUDE.md §5 — struktur zəmanət olmayan hər şey soft-coded-dir).
    /// </para>
    ///
    /// <para>
    /// <b>Oxuna bilməsə qapı AÇIQ sayılır</b> (fail-closed): limit portu susduğu üçün
    /// təhlükəsizlik yoxlamasını atlamaq, qapını söndürməyin ən asan yolunu yaradardı.
    /// Port ümumiyyətlə inject olunmayıbsa (test qoşqusu) — qapı işləmir.
    /// </para>
    /// </summary>
    private async Task<bool> IsLoginFaceGateEnabledAsync(TenantScope scope)
    {
        if (_limits is null) return true;
        try
        {
            return await _limits.GetBoolAsync(
                scope, KompasOS.Core.Domain.Policies.SystemLimitKey.FaceGateOnLoginEnabled)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex,
                "FACE_GATE_FLAG_UNAVAILABLE — açar oxunmadı, qapı AÇIQ sayılır (fail-closed).");
            return true;
        }
    }

    private void RouteAfterLogin(SystemRole role)
    {
        // TƏHLÜKƏSİZLİK FIX: əvvəl bu metod `role` parametrini TAMAMİLƏ iqnor edir və
        // hər kəsi "admin"-ə göndərirdi. Seller/CameraOperator login etdikdə shell
        // (header+sidebar) gizlənirdi, AMMA mərkəzdəki ContentControl-da AdminDashboardView
        // tam ekranda render olunurdu (DB health, işçi sayı, permission statistikası) —
        // CLAUDE.md-nin "görmək = səlahiyyət" qaydasının pozuntusu.
        // Kiosk-yönlü rollar TƏK mənbədən gəlir (`SystemRoleExtensions.IsKioskOnly`) —
        // eyni siyahı `ShellViewModel.ApplyAuthState`-də shell kilidini də qurur. Əvvəl
        // hər iki yerdə `is SystemRole.Seller` ayrıca yazılmışdı və birini yeniləyib
        // digərini unutmaq mümkün idi.
        // Satıcı ARTIQ kiosk qabığına atılmır — kiosk məntiqi adi proqramın «Mənim günüm»
        // bölməsinə köçürüldü (sahibin qərarı). Ayrıca kiosk yalnız ortaq terminal maşını
        // üçün qalır və ora `--kiosk` ilə açılır, rola görə yox.
        var route = role.IsKioskOnly()
            ? "my-day"
            : role switch
            {
                // K-13: kamera operatoru öz İŞ YERİNƏ düşür. Əvvəl o da «kiosk»-a gedirdi
                // və bu, kilidin açılmasını mənasız edərdi: yan menyu görünsə də, açılan
                // ekran yenə kiosk olardı. Onun yeganə vəzifəsi qayıdışları təsdiqləməkdir.
                SystemRole.CameraOperator => "leave-verification",

                // 2026-09-21: Mağaza Meneceri də ÖZ iş ekranına düşür, «admin»-ə yox.
                // Onun 7 vəzifəsindən GÜNDƏLİK olanı tabeldir (`can_fill_daily_attendance`);
                // qalanları (tapşırıq, performans, insident, filial söhbəti, hesabat)
                // yan menyudan əlçatandır. Əvvəl o da idarəetmə panelinə düşürdü — orada
                // isə DB sağlamlığı, icazə statistikası kimi ona aid OLMAYAN bloklar var.
                SystemRole.StoreManager => "daily-attendance",

                _ => "admin",
            };

        _nav.NavigateTo(route);

        // ─────────────────────────────────────────────────────────────────────
        // Y-64 — «Uğurlu» yazır, sidebar açılır, mərkəzdə isə HƏLƏ LOGIN FORMU qalır.
        //
        // `admin` marşrutu `can_view_system_health` VƏ YA `can_view_employee_reports`
        // tələb edir. Hər ikisi olmayan aktor üçün `NavigateTo` `SetCurrent` çağırmır —
        // yəni `CurrentView` LoginView olaraq qalır, halbuki `IsShellVisible` artıq
        // `true`-dur. İstifadəçi «daxil oldum, amma ekran açılmadı» görür və səbəbini
        // bilmir.
        //
        // Defolt rollarda baş vermir; fərdi REVOKE halında baş verir — yəni məhz K-14
        // (fərdi icazələrin nəzərə alınması) düzəldiləndən sonra AKTİVLƏŞİR.
        //
        // Həll: keçid baş tutmayıbsa aktorun HƏQİQƏTƏN görə bildiyi ilk menyu elementinə
        // düşürük. Menyu artıq `HasPermission` ilə qurulub, yəni orada görünən hər route
        // marşrut qapısından da keçir — «görmək = səlahiyyət» pozulmur.
        // ─────────────────────────────────────────────────────────────────────
        if (!string.Equals(_nav.CurrentRoute, route, StringComparison.Ordinal))
            NavigateToFirstReachable(route);
    }

    /// <summary>
    /// İlk keçid rədd olunanda aktorun görə bildiyi ilk ekrana düşür.
    /// <para>
    /// Heç bir ekran əlçatan deyilsə naviqasiya OLDUĞU KİMİ qalır (login formu görünür) və
    /// istifadəçiyə AÇIQ səbəb yazılır — sükutla boş ekran göstərmək daha pisdir: istifadəçi
    /// proqramı sınıq sayar, halbuki problem icazə konfiqurasiyasındadır.
    /// </para>
    /// </summary>
    private void NavigateToFirstReachable(string attempted)
    {
        foreach (var route in FallbackRoutes)
        {
            if (string.Equals(route, attempted, StringComparison.Ordinal)) continue;

            _nav.NavigateTo(route);
            if (string.Equals(_nav.CurrentRoute, route, StringComparison.Ordinal))
            {
                _log.LogWarning(
                    "LOGIN_ROUTE_FALLBACK attempted={Attempted} landed={Landed} — aktorun " +
                    "ilkin ekrana icazəsi yoxdur (fərdi revoke ehtimalı).", attempted, route);
                return;
            }
        }

        StatusMessage = "Daxil oldunuz, lakin heç bir ekrana icazəniz yoxdur — " +
                        "administratorla əlaqə saxlayın.";
    }

    /// <summary>
    /// Ehtiyat marşrutlar — ƏN AZ səlahiyyət tələb edəndən başlayaraq.
    /// <c>profile</c> birincidir, çünki onun qapısı yalnız «daxil olmuş» olmaqdır, yəni
    /// autentifikasiyadan keçən hər kəs oraya düşə bilir.
    /// </summary>
    private static readonly string[] FallbackRoutes =
    {
        "profile", "daily-attendance", "leave-verification", "fines-review", "analytics",
    };
}
