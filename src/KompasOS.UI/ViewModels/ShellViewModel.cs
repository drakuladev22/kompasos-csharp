using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Ana pəncərənin ViewModel-i: sidebar nav-i, aktiv view, tema göstəricisi.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly INavigationService _nav;
    private readonly ICurrentActorContext _actor;
    private readonly ISessionLifecycle? _sessions;
    private readonly IEmployeeRepository? _employees;
    private readonly ISchemaMigrationStatus? _migrationStatus;

    [ObservableProperty] private UserControl? _currentView;
    [ObservableProperty] private string? _currentRoute;
    /// <summary>
    /// Defolt <c>false</c> — yan menyu yığılmış (64 px, yalnız ikon + ToolTip) açılır.
    /// Genişlənmiş 240 px rejim (ad etiketləri ilə) menyunun ƏN YUXARISINDAKI hamburger
    /// düyməsi ilə açılır — bax <c>AppSidebar.ToggleButton</c>.
    /// </summary>
    [ObservableProperty] private bool _isSidebarExpanded;

    /// <summary>
    /// UI Shell chrome-un görünmə şərti: yalnız istifadəçi authenticated olub kiosk-a
    /// bağlanmayıbsa header/sidebar/status bar göstərilir. Auth-dan əvvəl LoginView
    /// tam ekranı doldurur (Kompas "görmək = səlahiyyət" qaydası).
    /// </summary>
    public bool IsAuthenticated => _actor.IsAuthenticated;
    /// <summary>
    /// Shell chrome görünürmü.
    ///
    /// <para>
    /// <b>Niyə lisenziya bloku HƏLƏ DƏ burada, popup olmasına baxmayaraq:</b> örtük opaqdır
    /// və arxanı gizlədir, LAKİN gizlətmək ≠ söndürmək. Shell vizual ağacda qalsaydı,
    /// Tab düyməsi ilə fokus örtüyün ARXASINDAKI yan menyu düymələrinə keçə bilərdi —
    /// istifadəçi görmədiyi düyməni basardı. İki qat qəsdəndir: örtük gözü, bu şərt isə
    /// klaviaturanı bağlayır.
    /// </para>
    /// </summary>
    public bool IsShellVisible => _actor.IsAuthenticated && !IsLicenseBlocked;

    /// <summary>
    /// Lisenziya bloklandıqda göstərilən POPUP-ın məzmunu (<c>LicenseBlockedView</c>).
    ///
    /// <para>
    /// <b>Niyə xassə, marşrut deyil:</b> əvvəl bloklama AYRICA EKRANA naviqasiya idi —
    /// istifadəçi işlədiyi ekranı itirirdi, blok açılanda isə kod onu «hansı ekrana
    /// qaytarım?» sualı ilə geri sürükləməli olurdu (və sessiya yoxdursa login-ə atırdı).
    /// Xəta məzmunu proqramın ÜSTÜNDƏ görünməlidir, proqramı ƏVƏZ ETMƏMƏLİDİR.
    /// Popup tam pəncərəni örtür və OPAQDIR — yəni arxadakı bölmələr yenə görünmür.
    /// </para>
    /// </summary>
    [ObservableProperty] private object? _licenseBlockedView;



    /// <summary>
    /// Lisenziya bloklanıbmı — bloklananda shell TAMAMİLƏ gizlənir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="IsShellVisible"/> yalnız autentifikasiya və kiosk
    /// kilidini nəzərə alırdı. Lisenziya bloklananda naviqasiya <c>license-blocked</c>
    /// marşrutuna keçirdi, LAKİN o, shell-in MƏRKƏZİNDƏKİ <c>ContentControl</c>-dur —
    /// header, yan menyu, status sətri və şirkət seçicisi yerində qalırdı. Yəni «lisenziya
    /// aktiv deyil» ekranında istifadəçi hələ də bölmələrin siyahısını, öz rolunu və
    /// şirkət adını görürdü.
    /// </para>
    /// <para>
    /// Bu, təhlükəsizlik qapısı DEYİL — həqiqi qapı serverdədir. Lakin lisenziyası
    /// bitmiş quraşdırmada proqramın strukturunu göstərmək məhz «görmək = səlahiyyət»
    /// qaydasının pozuntusudur: bağlı ekran bağlı görünməlidir.
    /// </para>
    /// <para>
    /// <b>Niyə kiosk kilidi ilə eyni naxış:</b> ikisi də «autentifikasiya var, amma shell
    /// göstərilmir» halıdır. Ayrı mexanizm qursaydıq, biri dəyişəndə digəri sükutla
    /// köhnələrdi.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _isLicenseBlocked;

    partial void OnIsLicenseBlockedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsShellVisible));
        // Bloklu vəziyyətdə menyu boş olmalıdır: gizli shell açılanda köhnə siyahı
        // bir an görünərdi.
        RefreshNavItems();
    }

    /// <summary>
    /// Header-in avatar blokunun BİRİNCİ sətri — daxil olmuş işçinin adı.
    ///
    /// <para>
    /// <b>Əvvəl sabit boş sətir idi:</b> <see cref="ICurrentActorContext"/> yalnız
    /// <c>ActorId</c> və <c>ActorRole</c> saxlayır, ad orada yoxdur. İndi ad
    /// <c>employees</c> sətrindən oxunur (<see cref="LoadActorIdentityAsync"/>) — şəkillə
    /// EYNİ sorğudan, ona görə əlavə yük yoxdur. Repozitoriya verilməyibsə sətir boş
    /// qalır və header onu tamamilə gizlədir (rol sətri tək qalır).
    /// </para>
    /// </summary>
    [ObservableProperty] private string _actorDisplayName = string.Empty;

    /// <summary>
    /// Header avatarındakı profil şəkli. <c>null</c> olanda avatar
    /// <see cref="ActorInitials"/>-ə düşür — şəkil yükləməmiş istifadəçinin halı budur.
    /// </summary>
    [ObservableProperty] private System.Windows.Media.ImageSource? _actorPhoto;

    /// <summary>Header-in avatar blokunun İKİNCİ sətri — rolun Azərbaycanca adı.</summary>
    public string ActorRoleLabel => _actor.IsAuthenticated ? RoleLabel(_actor.ActorRole) : string.Empty;

    /// <summary>
    /// Avatar kvadratındakı hərflər — şəkil OLMAYANDA göstərilir.
    ///
    /// <para>
    /// Ad varsa ondan götürülür («Rəşad Tağıyev» → «RT»; qısaltmanı
    /// <c>AvatarControl</c> özü edir). Ad hələ yüklənməyibsə və ya repozitoriya
    /// qoşulmayıbsa rolun qısaltmasına düşür — boş avatar göstərməkdənsə rol göstərmək
    /// istifadəçiyə daha çox şey deyir.
    /// </para>
    /// </summary>
    public string ActorInitials =>
        !string.IsNullOrWhiteSpace(ActorDisplayName) ? ActorDisplayName
        : _actor.IsAuthenticated ? RoleInitials(_actor.ActorRole)
        : string.Empty;

    partial void OnActorDisplayNameChanged(string value) => OnPropertyChanged(nameof(ActorInitials));

    private static string RoleLabel(SystemRole role) => role switch
    {
        SystemRole.Root => "Root",
        SystemRole.Ceo => "CEO",
        SystemRole.Admin => "Admin",
        SystemRole.HrAdmin => "HR Admin",
        SystemRole.StoreManager => "Mağaza Meneceri",
        SystemRole.CameraOperator => "Kamera Nəzarətçisi",
        SystemRole.Seller => "Satıcı",
        _ => string.Empty,
    };

    private static string RoleInitials(SystemRole role) => role switch
    {
        SystemRole.Root => "RT",
        SystemRole.Ceo => "CE",
        SystemRole.Admin => "AD",
        SystemRole.HrAdmin => "HR",
        SystemRole.StoreManager => "MM",
        SystemRole.CameraOperator => "KN",
        SystemRole.Seller => "ST",
        _ => "?",
    };

    public ObservableCollection<NavItem> NavItems { get; } = new();

    public SnackbarMessageQueue NotificationQueue { get; }

    /// <summary>
    /// Bazada tətbiq olunmamış miqrasiya var — shell zolağı (bax <see cref="ISchemaMigrationStatus"/>).
    ///
    /// <para>
    /// <b>Yalnız Root:</b> «Miqrasiyaları tətbiq et» düyməsi Root panelindədir və marşrut
    /// <c>RootOnly</c>-dir. CEO zolağı görsəydi, edə bilmədiyi işi ona deyərdik — «görmək =
    /// səlahiyyət» qaydasının əksi. Şərt menyudakı «Root Control» elementi ilə EYNİDİR.
    /// </para>
    /// </summary>
    public bool HasPendingMigrations =>
        IsRootSession && _migrationStatus is { Pending.Count: > 0 };

    /// <summary>Zolağın mətni — fayl adları ilə; uzun siyahı qısaldılır, say itmir.</summary>
    public string PendingMigrationsText => HasPendingMigrations
        ? DescribePending(_migrationStatus!.Pending)
        : string.Empty;

    private bool IsRootSession => _actor.IsAuthenticated && _actor.ActorRole == SystemRole.Root;

    /// <summary>Zolaq bir sətirdir — köhnə bazada onlarla fayl gözləyə bilər.</summary>
    private const int MaxNamedMigrations = 3;

    private static string DescribePending(IReadOnlyList<string> pending)
    {
        var named = string.Join(", ", pending.Take(MaxNamedMigrations));
        var rest = pending.Count > MaxNamedMigrations ? $" və daha {pending.Count - MaxNamedMigrations}" : string.Empty;
        var head = pending.Count == 1
            ? $"Bazada tətbiq olunmamış miqrasiya var: {named}."
            : $"Bazada tətbiq olunmamış {pending.Count} miqrasiya var: {named}{rest}.";
        return head + " Tətbiq olunana qədər yeni versiyanın bəzi bölmələri görünmür — " +
               "Root panelində «Miqrasiyaları tətbiq et» düyməsini basın.";
    }

    private void NotifyPendingMigrations()
    {
        OnPropertyChanged(nameof(HasPendingMigrations));
        OnPropertyChanged(nameof(PendingMigrationsText));
    }

    /// <summary>
    /// Root daxil olanda qovluğu reyestrlə müqayisə edir — fonda, gözlənilmədən: login anında
    /// UI axını bazanı gözləməməlidir (CLAUDE.md — donmalar). Digər rollar üçün sorğu
    /// GÖNDƏRİLMİR: nəticəni görməyəcəkləri halda pooler-in 15 bağlantısından birini tutmaq olardı.
    /// </summary>
    private void BeginMigrationStatusCheck()
    {
        if (_migrationStatus is null || !IsRootSession) return;
        _ = CheckMigrationStatusAsync(_migrationStatus);
    }

    private static async Task CheckMigrationStatusAsync(ISchemaMigrationStatus status)
    {
        try
        {
            await status.RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Xidmət özü istisna atmır; bu qat yalnız müqavilə pozulsa fire-and-forget
            // tapşırığın sükutla itməməsi üçündür.
            Serilog.Log.Warning(ex, "MIGRATION_STATUS_CHECK_FAILED");
        }
    }

    /// <param name="sessions">
    /// Y-06 — çıxış sessiyanı SERVERDƏ də ləğv edir. Yalnız yerli təmizləmə etsəydik,
    /// sətir `auth_sessions`-da açıq qalar və oğurlanmış token öz müddəti bitənədək
    /// işləyərdi. Nullable — mövcud shell testləri sessiya qoşqusu qurmur.
    /// </param>
    /// <param name="employees">
    /// Header-in avatarı üçün YEGANƏ mənbə: ad və profil şəkli <c>employees</c> sətrindən
    /// oxunur. Nullable — shell testləri mini-konteyner qurur və orada repozitoriya yoxdur;
    /// olmadıqda avatar rolun hərflərinə düşür (əvvəlki davranış).
    /// </param>
    public ShellViewModel(
        INavigationService nav,
        ICurrentActorContext actor,
        SnackbarMessageQueue notificationQueue,
        ISessionLifecycle? sessions = null,
        ILicenseGate? license = null,
        IEmployeeRepository? employees = null,
        ISchemaMigrationStatus? migrationStatus = null)
    {
        _nav = nav;
        _actor = actor;
        _sessions = sessions;
        _employees = employees;
        _migrationStatus = migrationStatus;
        NotificationQueue = notificationQueue;

        // Miqrasiya vəziyyəti OPSİONALdır (shell testləri onu qurmur). `Changed` fon axınından
        // gəlir — lisenziya qapısı ilə eyni səbəbdən UI axınına ötürülür.
        if (migrationStatus is not null)
        {
            migrationStatus.Changed += (_, _) =>
            {
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is null || d.CheckAccess()) { NotifyPendingMigrations(); return; }
                d.BeginInvoke(new Action(NotifyPendingMigrations));
            };
        }

        // Lisenziya qapısı OPSİONALdır: test qoşquları mini-konteyner qurur və orada
        // `ILicenseGate` yoxdur. Yoxdursa shell mövcud qaydalarla işləyir — lisenziya
        // tətbiq olunmayan quraşdırmada davranış dəyişmir.
        if (license is not null)
        {
            IsLicenseBlocked = license.IsBlocked;
            license.Changed += (_, _) =>
            {
                // `Changed` arxa fon yoxlamasından gəlir — UI xassəsi yalnız UI axınında
                // dəyişdirilir, əks halda binding istisna atar.
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is null) { IsLicenseBlocked = license.IsBlocked; return; }
                d.BeginInvoke(new Action(() => IsLicenseBlocked = license.IsBlocked));
            };
        }
        _nav.Navigated += (_, _) =>
        {
            CurrentView = _nav.CurrentView;
            CurrentRoute = _nav.CurrentRoute;
        };
        _actor.AuthChanged += OnAuthChanged;
        RefreshNavItems();
    }

    private void OnAuthChanged(object? sender, EventArgs e)
    {
        // Auth mutasiyası fon thread-dən gələ bilər — UI thread-ə marshal et.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) ApplyAuthState();
        else dispatcher.BeginInvoke(new Action(ApplyAuthState));
    }

    /// <summary>
    /// Sonuncu dəfə göründüyü ŞİRKƏT. Vendor Root başlıqdan şirkəti dəyişəndə açıq ekran
    /// köhnə şirkətin datası ilə qalmamalıdır (bax <see cref="ReloadCurrentViewForNewTenant"/>).
    /// </summary>
    private Guid _lastActingTenantId;

    private void ApplyAuthState()
    {
        // KİOSK KİLİDİ YOXDUR. 2026-09-21-də rol kilidi götürüldü (Satıcı artıq adi proqramı
        // görür, kiosk funksiyaları «Şəxsi kabinet»dədir; bölmələri İCAZƏLƏR süzür),
        // 2026-09-27-də isə ayrıca kiosk terminalı da silindi — sahibin qərarı.
        RefreshNavItems();

        // ─────────────────────────────────────────────────────────────────────
        // ŞİRKƏT DƏYİŞDİKDƏ AÇIQ EKRAN YENİLƏNİR.
        //
        // `AuthChanged` login/çıxışdan başqa ŞİRKƏT SEÇİMİNDƏ də atəşlənir
        // (`ICurrentActorContext.SetActingTenant`). Bu blok olmasaydı vendor şirkəti
        // dəyişir, ekranda isə ƏVVƏLKİ şirkətin sətirləri qalırdı — və heç bir xəta
        // görünmürdü. İstifadəçi başqa şirkətin datasına baxıb onu yeni seçdiyi şirkətin
        // datası sanardı; bu, tenant izolyasiyasının ən təhlükəli görünüşüdür, çünki
        // tamamilə səssizdir.
        // ─────────────────────────────────────────────────────────────────────
        if (!_actor.IsAuthenticated)
        {
            _lastActingTenantId = Guid.Empty;
        }
        else
        {
            var acting = _actor.ActingScope.TenantId;
            if (acting != _lastActingTenantId)
            {
                var isFirstResolution = _lastActingTenantId == Guid.Empty;
                _lastActingTenantId = acting;

                // İlk təyinat login anındadır — orada naviqasiya onsuz da yenidən qurulur,
                // ona görə əlavə keçid etmirik (login ekranını özü ilə əvəz edərdi).
                if (!isFirstResolution) ReloadCurrentViewForNewTenant();
            }
        }

        OnPropertyChanged(nameof(IsAuthenticated));
        OnPropertyChanged(nameof(IsShellVisible));
        OnPropertyChanged(nameof(ActorRoleLabel));
        OnPropertyChanged(nameof(ActorInitials));
        NotifyPendingMigrations();

        BeginLoadActorIdentity();
        BeginMigrationStatusCheck();
    }

    /// <summary>
    /// Header avatarının ad və şəklini yükləyir.
    ///
    /// <para>
    /// <b>Niyə fon sorğusu:</b> ad/şəkil <c>employees</c> sətrindədir,
    /// <see cref="ICurrentActorContext"/>-də isə yalnız ID və rol var. Sorğunu
    /// <see cref="ApplyAuthState"/>-in içində GÖZLƏSƏYDİK, login anında UI axını bazanı
    /// gözləyərdi — bu layihədə məhz belə donmalar əsas problem olub (CLAUDE.md).
    /// </para>
    /// </summary>
    private void BeginLoadActorIdentity()
    {
        if (!_actor.IsAuthenticated)
        {
            // Çıxışda DƏRHAL təmizlənir: növbəti istifadəçi login ekranından keçərkən
            // əvvəlkinin şəkli bir an görünərdi.
            ActorDisplayName = string.Empty;
            ActorPhoto = null;
            return;
        }

        // ADI DƏRHAL GÖSTƏR. Login cavabı onu artıq gətirib və kontekstdə saxlayıb, yəni
        // burada gözləmək üçün heç bir səbəb yoxdur. Aşağıdakı sorğu yalnız ŞƏKLİ (və
        // lazım gəlsə adın dəqiqləşdirilməsini) gətirir.
        if (!string.IsNullOrWhiteSpace(_actor.ActorDisplayName))
            ActorDisplayName = _actor.ActorDisplayName;

        if (_employees is null) return;

        _ = LoadActorIdentityAsync(_actor.ActingScope.TenantId, _actor.ActorId);
    }

    private async Task LoadActorIdentityAsync(Guid tenantId, Guid actorId)
    {
        try
        {
            var employee = await _employees!.GetByIdAsync(tenantId, actorId).ConfigureAwait(true);

            // KÖHNƏLMİŞ NƏTİCƏ ATILIR. Sorğu davam edərkən istifadəçi çıxıb başqası daxil
            // ola bilər; nəticəni yoxlamadan yazsaydıq header-də BİR adamın şəkli,
            // altında BAŞQASININ rolu görünərdi.
            if (!_actor.IsAuthenticated || _actor.ActorId != actorId) return;
            if (employee is null) return;

            ActorDisplayName = employee.FullName;
            ActorPhoto = ProfilePhotoImage.TryDecode(employee.ProfilePhotoUrl);
        }
        catch (Exception ex)
        {
            // Avatar İKİNCİ DƏRƏCƏLİ məlumatdır: sorğu sınsa header rolun hərfləri ilə
            // qalır və proqram işləməyə davam edir. Səbəb jurnala yazılır — sükutla
            // buraxılmır, çünki bütün header-lərdə şəklin yoxa çıxması diaqnoz tələb edir.
            Serilog.Log.Debug(ex, "ACTOR_IDENTITY_UNAVAILABLE actor={Actor}", actorId);
        }
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏTİN OLMASI»: icazəsi olmayan menyu elementi göz qabağında BOZ
    /// deyil, tamamilə əlavə olunmur. Auth-dan əvvəl və ya kiosk lockdown-da menu
    /// tamamilə boşdur — LoginView Shell mərkəzini doldurur.
    /// </summary>
    public void RefreshNavItems()
    {
        NavItems.Clear();

        // Unauthenticated: LoginView tam pəncərəni doldurur, heç bir menu yoxdur.
        if (!_actor.IsAuthenticated) return;

        // Lisenziya bloklanıb: bağlı ekranda bölmələrin siyahısı görünməməlidir.
        // `IsShellVisible` onsuz da shell-i gizlədir, lakin siyahını da boşaltmaq
        // lazımdır — əks halda lisenziya bərpa olunanda köhnə (ola bilsin artıq
        // etibarsız) menyu bir an görünərdi.
        if (IsLicenseBlocked) return;

        // ─────────────────────────────────────────────────────────────────────
        // BUG FIX — MENYU FƏRDİ İCAZƏLƏRİ GÖRMÜRDÜ.
        //
        // Əvvəl `PermissionCatalog.DefaultsByRole[_actor.ActorRole]` oxunub bütün
        // sidebar YALNIZ ROL-DEFOLTUNDAN qurulurdu. Nəticə iki istiqamətdə səhv idi:
        //   • fərdi GRANT almış istifadəçi bölməni menyuda GÖRMÜRDÜ (icazəsi olsa da);
        //   • fərdi REVOKE olunmuş istifadəçi bölməni GÖRÜRDÜ və klikləyəndə izahsız
        //     `UnauthorizedAccessException` alırdı — «görmək = səlahiyyət» qaydasının
        //     birbaşa pozuntusu (CLAUDE.md).
        // Üstəlik indeksator naməlum rol üçün `KeyNotFoundException` atıb bütün
        // naviqasiyanı boş qoyurdu.
        //
        // `ICurrentActorContext.HasPermission` düzgün sıranı tətbiq edir:
        // DENY > GRANT > rol-defolt. Route qapısı (`RouteAccessPolicy`) da eyni
        // mənbəyə baxır — menyu ilə naviqasiya artıq fərqli cavab vermir.
        // ─────────────────────────────────────────────────────────────────────
        bool Has(Permission permission) => _actor.HasPermission(permission);

        // ─────────────────────────────────────────────────────────────────────
        // QRUPLAŞDIRMA. Root-da 31 element olur və adsız relsdə onlar ayırd edilə
        // bilmir. Elementlər əvvəlcə mövzu siyahılarına yığılır, menyuya isə yalnız
        // SONDA köçürülür — beləliklə BOŞ qrupun başlığı heç vaxt görünmür.
        //
        // ⚠ QRUPLAŞDIRMA İCAZƏ MƏNTİQİNƏ TOXUNMUR. Aşağıdakı bütün `if (Has(...))`
        // şərtləri olduğu kimi qalır; dəyişən yalnız elementin HANSI siyahıya
        // düşməsidir. «Görmək = səlahiyyət» qaydası pozulmur: icazəsi olmayan element
        // siyahıya heç düşmür, deməli başlığı da yaranmır.
        // ─────────────────────────────────────────────────────────────────────
        var daily = new List<NavItem>();        // gündəlik əməliyyat
        var money = new List<NavItem>();        // cərimə və satış
        var people = new List<NavItem>();       // işçi kadrları
        var org = new List<NavItem>();          // təşkilat skeleti
        var reports = new List<NavItem>();      // hesabat və analitika
        var integration = new List<NavItem>();  // xarici sistemlər
        var system = new List<NavItem>();       // quraşdırma və bərpa

        // Hər kəs öz profilinə çıxış (admin-tier rolları)
        NavItems.Add(new NavItem("profile", "Profil", "AccountBoxOutline"));
        // «Mənim günüm» — hər işçiyə açıqdır (öz fasiləsi, icazəsi, cəriməsi, xalı).
        // Profil ilə yanaşı durur: ikisi də «mən» bölməsidir, qrupsuzdur.
        // «Mənim günüm» ADI DƏYİŞDİ (2026-09-21, sahibin qeydi). Həmin ad bölmənin nə
        // olduğunu demirdi — gündəlik təqvim kimi oxunurdu, halbuki burada cərimə, xal,
        // məzuniyyət, növbə, filial köçürməsi və fasilə var. «Şəxsi kabinet» AR HR/dövlət
        // sistemlərində işçinin öz-xidmət bölməsinin standart adıdır, yəni istifadəçi onu
        // izahsız tanıyır.
        NavItems.Add(new NavItem("my-day", "Şəxsi kabinet", "AccountCircleOutline"));

        // HR/Users bölməsi
        //
        // #60/#62 — MENYU MARŞRUTDAN DAR İDİ. Hər ikisi `can_manage_employees` tələb
        // edirdi, marşrut isə `AnyOf(CanManageEmployees, CanViewEmployeeReports)` və
        // `AnyOf(CanManageEmployees, CanControlUserPermissions)` qəbul edir. Nəticədə
        // Mağaza Meneceri «İşçilər» ekranına icazəli idi, menyuda isə görmürdü — və
        // Root paneldən fərdi GRANT versən belə element yaranmırdı.
        if (Has(Permission.CanManageEmployees) || Has(Permission.CanViewEmployeeReports))
            people.Add(new NavItem("employees", "İşçilər", "AccountGroupOutline"));
        if (Has(Permission.CanManageEmployees) || Has(Permission.CanControlUserPermissions))
            people.Add(new NavItem("users", "İstifadəçi İdarəetməsi", "AccountEditOutline"));
        // Y-53: «Sənədlər» ƏVVƏL `can_manage_employees` blokunda idi, marşrut isə
        // `can_manage_employee_documents` tələb edir → HR menyuda görür, klikləyir, izahsız
        // rədd alırdı. Menyu ilə marşrut EYNİ bayrağa baxmalıdır.
        if (Has(Permission.CanManageEmployeeDocuments))
            people.Add(new NavItem("documents", "Sənədlər", "FileDocumentMultipleOutline"));
        // Təşkilat skeleti — vəzifə və filial reyestri EYNİ flag arxasındadır
        // (`can_manage_positions`, ROOT_CEO hardlock). Səbəb `App.xaml.cs`-də «stores»
        // route-unun qeydiyyatında yazılıb: kataloqda mağaza üçün ayrıca flag yoxdur və
        // filialın saat qurşağını dəyişmək gecikmə hesablamasına təsir etdiyi üçün bu
        // səlahiyyət Mağaza Menecerinə deleqasiya oluna bilməz.
        //
        // Menyu ilə route qapısı EYNİ flag-a baxır — «görmək = səlahiyyət»: burada
        // görünən element həmişə açıla bilir, açıla bilməyən element isə heç görünmür.
        if (Has(Permission.CanManagePositions))
        {
            org.Add(new NavItem("positions", "Vəzifələr", "Sitemap"));
            org.Add(new NavItem("stores", "Filiallar", "StoreOutline"));
        }

        // #43 — cihaz reyestri. Ayrıca `if`-dədir, çünki `can_manage_devices` filial/vəzifə
        // reyestrindən FƏRQLİ bayraqdır: IT admini cihazları idarə edir, təşkilat skeletini yox.
        if (Has(Permission.CanManageDevices))
        {
            org.Add(new NavItem("devices", "Cihazlar", "MonitorMultiple"));
        }

        // #61 — toplu əməliyyatlar. HR işidir, ona görə «İnsanlar» qrupundadır.
        if (Has(Permission.CanPerformBulkOperations))
            people.Add(new NavItem("bulk-operations", "Toplu Əməliyyatlar", "AccountMultipleCheck"));

        // #61 — «Nə Yeni?» versiya jurnalı. Marşrutla EYNİ şərt: iki bayraqdan biri.
        if (Has(Permission.CanViewWhatsNew) || Has(Permission.CanPublishWhatsNew))
            system.Add(new NavItem("whats-new", "Yeniliklər", "NewBox"));

        // #17/#30 — ödənişlər. Marşrutla EYNİ şərt; «Sistem» qrupundadır, çünki lisenziya
        // və onun ödənişi gündəlik mağaza işi deyil, quraşdırmanın özünə aiddir.
        if (Has(Permission.CanManageLicense))
            system.Add(new NavItem("payments", "Ödənişlər", "CashMultiple"));

        // #61 — sahə hesabatları (mağaza auditi + insident). Gündəlik əməliyyat işidir.
        if (Has(Permission.CanConductStoreAudit))
            daily.Add(new NavItem("field-reports", "Sahə Hesabatları", "ClipboardAlertOutline"));

        // #61 — performans qiymətləndirməsi.
        if (Has(Permission.CanConductPerformanceReview))
            people.Add(new NavItem("performance-reviews", "Performans", "StarCheckOutline"));

        // #26 — işdən çıxma checklist-i. Sənəd axınıdır, «İnsanlar» qrupundadır.
        if (Has(Permission.CanManageEmployeeDocuments))
            people.Add(new NavItem("offboarding", "İşdən Çıxma", "AccountOffOutline"));

        // #26 — davranış/fırıldaq konsolu. Marşrutla EYNİ şərt: yalnız Root/CEO.
        if (_actor.ActorRole is SystemRole.Root or SystemRole.Ceo)
            people.Add(new NavItem("fraud-console", "Fırıldaq Konsolu", "AccountSearchOutline"));

        // #61 — işdən çıxma riski. HR analitikasıdır, ona görə «İnsanlar» qrupundadır.
        if (Has(Permission.CanViewAttritionRisk))
            people.Add(new NavItem("attrition-risk", "İşdən Çıxma Riski", "AccountAlertOutline"));

        // #61 — istisna qutusu. Gündəlik nəzarət işidir.
        if (Has(Permission.CanViewExceptions))
            daily.Add(new NavItem("exceptions", "İstisna Qutusu", "AlertDecagramOutline"));

        // #61 — açıq sessiyalar. Təhlükəsizlik ekranıdır, «Sistem» qrupundadır.
        if (Has(Permission.CanRevokeSessions))
            system.Add(new NavItem("sessions", "Açıq Sessiyalar", "AccountKeyOutline"));

        // #61 — fövqəladə giriş. Marşrutla EYNİ şərt: iki bayraqdan biri kifayətdir.
        if (Has(Permission.CanManageBreakGlass) || Has(Permission.CanApproveBreakGlass))
            system.Add(new NavItem("break-glass", "Fövqəladə Giriş", "ShieldKeyOutline"));

        // Qayıdış təsdiqi — kamera operatorunun əsas iş yeri. Cərimə icmalından AYRI
        // səlahiyyətdir: operator təsdiq verir, cəriməyə isə HR/CEO baxır (vəzifə ayrılığı).
        //
        // K-16: eyni ekranda CÜT NƏZARƏT bölməsi də var və onu YALNIZ
        // `can_approve_dual_control_override` daşıyan HR_Admin görür. Həmin flag kamera
        // flag-ı ilə eyni adamda TOPLANA BİLMİR (anti-fraud), ona görə menyu elementi
        // hər iki flag üçün yaradılır — əks halda düzəlişi təsdiqləyə biləcək yeganə rol
        // ekrana çıxış yolu tapa bilməzdi.
        if (Has(Permission.CanVerifyReturns) || Has(Permission.CanApproveDualControlOverride))
            daily.Add(new NavItem("leave-verification", "Qayıdış Təsdiqi", "ClockCheckOutline"));

        // STEP C — SƏHƏR CHECK-IN TƏSDİQ NÖVBƏSİ.
        //
        // <b>Nə sınmışdı:</b> `attendance-approval` marşrutu qeydiyyatdan keçmişdi, ekran,
        // ViewModel və use-case tam yazılmışdı və DI-da idi — LAKİN heç bir menyuda yox idi
        // və heç bir kod ona `NavigateTo` etmirdi. Yəni kamera operatoru səhər gələnlərin
        // təsdiq növbəsini proqramın İÇİNDƏN heç cür aça bilmirdi; ekran yalnız skrinşot
        // alətinin siyahısında yaşayırdı. Gündəlik əməliyyatın bir addımı tamamilə əlçatmaz idi.
        //
        // İcazə şərti marşrutun öz siyasəti ilə EYNİ saxlanılır (`CanVerifyReturns`) —
        // menyuda görünən, lakin açılmayan element ən pis variantdır.
        if (Has(Permission.CanVerifyReturns))
            daily.Add(new NavItem("attendance-approval", "Gəliş Təsdiqi", "AccountCheckOutline"));

        if (Has(Permission.CanFillDailyAttendance))
            daily.Add(new NavItem("daily-attendance", "Gündəlik Tabel", "ClipboardTextClockOutline"));

        // Elan/bayram yaratma. Elanları OXUMAQ üçün icazə lazım deyil (hər işçi öz
        // səhifəsində görür) — bu element yalnız YAZMA yoludur, ona görə flag arxasındadır.
        if (Has(Permission.CanBroadcastAnnouncements))
            daily.Add(new NavItem("announcements", "Elanlar", "BullhornOutline"));

        // Tapşırıqlar. Menyu ilə route qapısı EYNİ bayraqlara baxır — görünən element
        // həmişə açıla bilir, açıla bilməyən element isə heç görünmür.
        //
        // İki bayraq bir-birini ƏVƏZ ETMİR: `can_view_employee_reports` başqalarının iş
        // lövhəsini GÖRMƏK, `can_assign_tasks` isə tapşırıq YARATMAQ deməkdir. Yalnız
        // yaratma bayrağı olan adam ekrana girir, lakin lövhəni görmür.
        if (Has(Permission.CanViewEmployeeReports) || Has(Permission.CanAssignTasks))
            daily.Add(new NavItem("tasks", "Tapşırıqlar", "ClipboardCheckOutline"));
        if (Has(Permission.CanApproveTaskEvidence))
            daily.Add(new NavItem("task-review", "Tapşırıq Təsdiqi", "ClipboardTextSearchOutline"));

        // Cərimə axını.
        // K-18: «Cərimə İcmalı» ekranında artıq İŞÇİ ETİRAZLARI bölməsi də var və onun qapısı
        // `can_approve_leave_appeal`-dır. Route policy onsuz da hər iki flag-i qəbul edir;
        // menyu yalnız `can_publish_fines`-ə baxsaydı, cərimə nəşr səlahiyyəti geri alınmış
        // HR_Admin etirazlara baxa bilməzdi (ekran mövcud, yol yox).
        if (Has(Permission.CanPublishFines) || Has(Permission.CanApproveLeaveAppeal))
            money.Add(new NavItem("fines-review", "Cərimə İcmalı", "CashMultiple"));
        // #62 — marşrut `AnyOf(CanManageFineTypes, CanPublishFines)` qəbul edir;
        // menyu isə yalnız ikincisini tanıyırdı.
        if (Has(Permission.CanPublishFines) || Has(Permission.CanManageFineTypes))
            money.Add(new NavItem("fine-management", "Aylıq İcmal", "CashSync"));

        // Aylıq Excel ixracı — «görmək = səlahiyyət»: flag yoxdursa element ümumiyyətlə
        // yaradılmır. Burada `defaults` yox, `_actor.HasPermission` istifadə olunur: fərdi
        // grant/revoke yalnız orada nəzərə alınır (DENY qazanır) və route policy də eyni
        // mənbəyə baxır — menyu ilə naviqasiya qapısı fərqli cavab verməsin.
        if (_actor.HasPermission(Permission.CanExportReports))
            reports.Add(new NavItem("monthly-reports", "Aylıq Hesabatlar", "FileExcelOutline"));

        // POS/Ops
        if (Has(Permission.CanManageWorkModes)
            || Has(Permission.CanManageFineTypes)
            || Has(Permission.CanManageLeaveTypes))
            org.Add(new NavItem("catalog", "Kataloqlar", "FormatListBulletedType"));
        if (Has(Permission.CanManageSalesPoints))
            money.Add(new NavItem("sales-review", "Satış İcmalı", "StoreCheckOutline"));
        if (Has(Permission.CanResolveSyncConflicts))
            system.Add(new NavItem("sync-conflicts", "Sinxron Ziddiyyətlər", "SourceMerge"));
        if (Has(Permission.CanManageCampaignPeriods))
            org.Add(new NavItem("campaigns", "Kampaniyalar", "MegaphoneOutline"));
        // KPI xalları və hədiyyələr — hər element öz marşrutunun flag-i ilə gəlir.
        if (Has(Permission.CanApproveSalesPoints))
            money.Add(new NavItem("sales-points-monthly", "Aylıq Satış Xalları", "StarCircleOutline"));
        if (Has(Permission.CanFulfilRewards))
            money.Add(new NavItem("reward-requests", "Hədiyyə Sorğuları", "GiftOpenOutline"));
        if (Has(Permission.CanManageRewards))
            money.Add(new NavItem("reward-catalog", "Hədiyyə Kataloqu", "GiftOutline"));
        // Y-31 — cərimə yazma səlahiyyəti olan (defolt: yalnız Kamera Operatoru) ekranı görür.
        if (Has(Permission.CanIssueFines))
            money.Add(new NavItem("manual-fine", "Manual Cərimə", "CameraOutline"));
        // Y-62 — `can_manage_export_corrections` flag-i kataloqda vardı, UI qarşılığı YOX idi:
        // HR aylıq tabeldəki səhvi düzəltmək üçün yeganə yol bazaya əl ilə müdaxilə olardı.
        if (Has(Permission.CanManageExportCorrections))
            org.Add(new NavItem("export-corrections", "İxrac Düzəlişləri", "FileDocumentEditOutline"));
        // Y-28 — `can_manage_leave_balances` flag-i kataloqda vardı, use case və repository
        // hazır idi, UI qarşılığı YOX idi: işçinin illik məzuniyyət sorğusu bazaya düşüb
        // orada QALIRDI — HR-in onu görəcəyi yer yox idi.
        if (Has(Permission.CanManageLeaveBalances))
        {
            org.Add(new NavItem("annual-leave-approvals", "İllik Məzuniyyət", "CalendarCheck"));
            // Bayram təqvimi eyni qapıdadır: nəticəsi birbaşa balansdan çıxan gündür.
            org.Add(new NavItem("holiday-calendar", "Bayram Təqvimi", "CalendarStar"));
        }
        // Y-10 — üz nəzarəti faktiki olaraq mövcud deyildi: qeydiyyatı aparacaq ekran yox idi,
        // ona görə heç bir işçinin etalon vektoru olmurdu və üz qapısı hər kəs üçün əbədi
        // «tətbiq olunmur» qaytarırdı.
        if (Has(Permission.CanManageEmployees))
            org.Add(new NavItem("face-enrollment", "Üz Qeydiyyatı", "FaceRecognition"));

        // BACKLOG-1 — kamera nəzarətçisinin filial əhatəsi. Bu ekran olmadan təyinat
        // YAZILA BİLMİRDİ və `CanSeeStore` fail-closed olduğuna görə hər nəzarətçi boş
        // ekran görürdü. Menyu qapısı marşrut qapısı ilə EYNİ flag-dədir
        // (`ProductionRoutePolicies`); ayrılsa `MenuRouteParityTests` sınar.
        if (Has(Permission.CanManageEmployees))
            org.Add(new NavItem("camera-operator-stores", "Kamera Nəzarəti — Filiallar", "Cctv"));

        // İnteqrasiya / Konfiqurasiya
        // #62 — marşrut `AnyOf(CanManageErpConnections, CanManageErpServers)` qəbul edir.
        if (Has(Permission.CanManageErpServers) || Has(Permission.CanManageErpConnections))
            integration.Add(new NavItem("erp", "1C Serverlər", "ServerNetwork"));
        if (Has(Permission.CanManageTelegramConfig))
            integration.Add(new NavItem("telegram", "Telegram Bot", "SendCircleOutline"));
        if (Has(Permission.CanManageWebhooks))
            integration.Add(new NavItem("webhooks", "Webhook-lar", "Webhook"));
        if (Has(Permission.CanManagePlugins))
            integration.Add(new NavItem("plugins", "Modullar", "PuzzleOutline"));
        if (Has(Permission.CanSwitchDb))
            // «DatabaseSwitch» PackIconKind-də YOXDUR — bu sətir menyuda boş ikon verirdi
            // (NavItemIconKindValidityTests tapdı). Ən yaxın mövcud ad: DatabaseSyncOutline.
            system.Add(new NavItem("db-switch", "Baza Keçidi", "DatabaseSyncOutline"));
        if (Has(Permission.CanManageBackups))
            system.Add(new NavItem("backup", "Ehtiyat Nüsxə", "BackupRestore"));

        // Y-54 — ƏKS İSTİQAMƏTLİ uyğunsuzluq: menyu marşrutdan SƏRT idi.
        // «Brend» marşrutu `RootCeo()`, «Kamera Seçimi» isə `can_manage_devices` qəbul edir;
        // menyu isə hər ikisini `can_manage_system_limits` (ROOT_ONLY) arxasında saxlayırdı.
        // Nəticədə CEO-nun icazəsi VAR idi, amma menyuda element YOX idi — yəni funksiyaya
        // heç cür çata bilmirdi. Hər element indi ÖZ marşrutunun qapısı ilə gəlir.
        if (_actor.ActorRole is SystemRole.Root or SystemRole.Ceo)
            system.Add(new NavItem("branding", "Brend", "PaletteOutline"));
        if (Has(Permission.CanManageDevices))
            system.Add(new NavItem("camera-picker", "Kamera Seçimi", "CameraSwitchOutline"));
        if (Has(Permission.CanManageEmployeeDocuments))
            people.Add(new NavItem("compliance", "Sənəd Uyğunluğu", "FileCheckOutline"));
        // Blocker #8: `CanManageShifts` menyusunda yeganə element «Kadr Şablonu» idi
        // və o, ANALİTİK təklif ekranını açırdı — növbə təyinatını yox. Matris ekranı
        // heç bir menyuda yox idi, yəni plan yalnız SQL ilə qurula bilirdi.
        //
        // MÖTƏRİZƏ MƏCBURİDİR: bu `if` mötərizəsiz idi və ikinci sətir əlavə edilsə
        // «Kadr Şablonu» ŞƏRTDƏN ÇIXIR — menyuda hamıya görünür, açılanda isə rədd olunur.
        // `MenuRouteParityTests` məhz bunu tutdu.
        if (Has(Permission.CanManageShifts))
        {
            people.Add(new NavItem("shift-matrix", "Növbə Matrisi", "CalendarMonthOutline"));
            people.Add(new NavItem("staffing", "Kadr Şablonu", "AccountMultipleCheckOutline"));
        }

        // #23 — növbə dəyişmə təsdiq növbəsi. `CanApproveShiftSwap` AYRI bayraqdır:
        // növbə planını quran adamla dəyişməni təsdiqləyən adam eyni olmaya bilər.
        if (Has(Permission.CanApproveShiftSwap))
            daily.Add(new NavItem("shift-swap-approvals", "Növbə Dəyişmə", "SwapHorizontalBold"));

        // #29 — filial köçürmə təsdiqi. HR/CEO işidir, gündəlik mağaza işi deyil, ona görə
        // «İnsanlar» qrupundadır.
        if (Has(Permission.CanApproveTransferRequest))
            people.Add(new NavItem("transfer-approvals", "Filial Köçürməsi", "AccountArrowRightOutline"));
        // #59 — MENYU QAPISI MARŞRUTDAN FƏRQLİ İDİ: marşrut
        // `AnyOf(CanManageShifts, CanViewEmployeeReports)` qəbul edir, menyu isə tamam
        // başqa flag-i (`CanFillDailyAttendance`) tələb edirdi. Admin və HR Admin ekrana
        // icazəli idi, menyuda isə element YOX idi.
        if (Has(Permission.CanManageShifts) || Has(Permission.CanViewEmployeeReports)
            || Has(Permission.CanFillDailyAttendance))
            daily.Add(new NavItem("overtime", "Əlavə İş Saatı", "ClockAlertOutline"));
        if (Has(Permission.CanManagePosThresholds))
            money.Add(new NavItem("pos-thresholds", "POS Hədləri", "GateAnd"));

        // Wave 4 — audit, dəstək, dev, dashboard builder, benchmark, digest, plugin wizard
        if (Has(Permission.CanViewAuditLogs))
            // «HistoryOutline» PackIconKind-də YOXDUR (audit EKRANINDA eyni səhv əvvəl
            // düzəldilmişdi, menyu sətri isə gözdən qaçmışdı). Mövcud ad: History.
            reports.Add(new NavItem("audit", "Audit Jurnalı", "History"));
        // Y-53: marşrut `can_view_technical_support` tələb edir (yalnız Root), menyu isə
        // `can_contact_support`-a baxırdı (Root/CEO/Admin/HrAdmin) → dörd roldan üçü
        // elementi görüb rədd alırdı. Marşrutun qapısı əsasdır.
        if (Has(Permission.CanViewTechnicalSupport))
            system.Add(new NavItem("support-inbox", "Dəstək Müraciətləri", "EmailAlertOutline"));
        // Filiallar arası söhbətin menyu bölməsi YOXDUR (sahibin qərarı, 2026-09-27: «əlavə
        // section olmasın»). Giriş sağ-aşağı söhbət düyməsidir (ChatLauncherView) — o, eyni
        // flag-ə (`CanUseBranchChat`) baxır; tam ekran görünüşü oradan «Tam ekranda aç» ilə açılır.
        if (Has(Permission.CanViewChatArchive))
            system.Add(new NavItem("chat-archive", "Söhbət Arxivi", "ArchiveOutline"));
        if (Has(Permission.CanManagePlugins))
        {
            integration.Add(new NavItem("dev-console", "Tərtibatçı Konsolu", "CodeBraces"));
            integration.Add(new NavItem("plugin-wizard", "Modul Quraşdır", "PuzzlePlus"));
        }
        // Y-53: menyuya ŞƏRTSİZ əlavə olunurdu, marşrut isə iki bayraqdan birini tələb edir.
        if (Has(Permission.CanViewDashboardBuilder) || Has(Permission.CanEditDashboardWidgets))
            reports.Add(new NavItem("dashboard-builder", "Panel Qurucusu", "ViewGridPlus"));
        if (Has(Permission.CanConfigureExecutiveDigest))
            reports.Add(new NavItem("digest-config", "İcra Xülasəsi", "EmailMultipleOutline"));
        // #60 — marşrut `AnyOf(CanViewEmployeeReports, CanExportReports)` qəbul edir.
        // Müqayisə ÇOX-FİLİALLIDIR: use-case yalnız bütün filialları görən aktora işləyir,
        // marşrut da bunu tələb edir (`RequiresAllStores`). #60 menecerə menyunu açmışdı —
        // o, ekranı açıb «texniki xəta» alırdı (canlı QA, 2026-10-04).
        if ((Has(Permission.CanExportReports) || Has(Permission.CanViewEmployeeReports))
            && _actor.CurrentStoreScope.Category == StoreScopeCategory.AllStores)
            reports.Add(new NavItem("benchmark", "Müqayisə", "ChartLineVariant"));

        // Y-53: «Analitika» da şərtsiz əlavə olunurdu.
        if (Has(Permission.CanViewEmployeeReports) || Has(Permission.CanExportReports))
            reports.Add(new NavItem("analytics", "Analitika", "ChartBar"));

        // Y-55: ANA SƏHİFƏYƏ QAYIDIŞ. `admin` marşrutu yalnız login-dən sonrakı ilkin keçid
        // idi — sidebar-da, header-də və loqoda ona aparan heç nə yox idi, yəni istifadəçi
        // hər hansı bölməyə keçdikdən sonra panelə YALNIZ çıxıb yenidən girməklə qayıda
        // bilirdi. Element marşrutun qapısı ilə eyni şərtdədir.
        if (Has(Permission.CanViewSystemHealth) || Has(Permission.CanViewEmployeeReports))
            NavItems.Add(new NavItem("admin", "Panel", "ViewDashboardOutline"));
        if (_actor.ActorRole == SystemRole.Root)
        {
            system.Add(new NavItem("root", "Root Control", "Cog"));
            system.Add(new NavItem("recovery", "Bərpa", "Lifebuoy"));
        }

        // Qrupları menyuya köçür. Başlıq YALNIZ dolu qrup üçün yazılır — boş qrupun
        // başlığı istifadəçiyə görmədiyi bölmənin MÖVCUDLUĞUNU sızdırardı və eyni
        // zamanda mənasız boş sətir yaradardı.
        Emit("GÜNDƏLİK", daily);
        Emit("CƏRİMƏ VƏ SATIŞ", money);
        Emit("İŞÇİLƏR", people);
        Emit("TƏŞKİLAT", org);
        Emit("HESABATLAR", reports);
        Emit("İNTEQRASİYA", integration);
        Emit("SİSTEM", system);

        void Emit(string title, List<NavItem> items)
        {
            if (items.Count == 0) return;
            NavItems.Add(NavItem.Header(title));
            foreach (var item in items) NavItems.Add(item);
        }
    }

    /// <summary>
    /// Cari route-a YENİDƏN keçid edir ki, ekran yeni şirkətin datasını yükləsin.
    ///
    /// <para>
    /// <b><see cref="CurrentView"/> əvvəlcə <c>null</c> edilir — bu, ŞƏRTDİR.</b> View-ların
    /// çoxu DI-da <c>Singleton</c>-dur, yəni <c>NavigateTo</c> EYNİ nüsxəni qaytarır.
    /// <c>[ObservableProperty]</c> isə bərabərliyi yoxlayır: eyni obyekti yenidən mənimsətmək
    /// <c>PropertyChanged</c> ATƏŞLƏMİR, ContentControl-un məzmunu dəyişmir, view vizual
    /// ağacdan çıxıb qayıtmır və <c>Loaded</c> hadisəsi işə düşmür — ekranlar isə datanı
    /// məhz <c>Loaded</c>-da yükləyir. Nəticədə keçid «edilmiş» sayılar, ekran isə köhnə
    /// qalardı.
    /// </para>
    ///
    /// <para>
    /// Route boşdursa (hələ heç yerə keçilməyib) heç nə edilmir.
    /// </para>
    /// </summary>
    private void ReloadCurrentViewForNewTenant()
    {
        var route = CurrentRoute;
        if (string.IsNullOrEmpty(route)) return;

        // GİRİŞ FORMU YENİDƏN YÜKLƏNMİR. Login axını hələ marşrut qurmamış ola bilər
        // (`CurrentRoute` hələ «login»-dir) və bu anda ikinci `AuthChanged` gəlsəydi —
        // məsələn şirkət təyin olunanda — ekran header/sidebar açıq halda GİRİŞ FORMUNU
        // yenidən çəkirdi. `CurrentView = null` isə vəziyyəti daha da pisləşdirirdi:
        // eyni nüsxə yenidən mənimsədilir, `Loaded` işə düşür, forma sıfırlanır.
        //
        // İkinci qat `NavigationService`-dədir (bax `IsPreAuthOnlyRoute`) — burada da
        // dayandırılır ki, `CurrentView = null` heç olmasa icra edilməsin və ekran
        // bir anlıq boşalmasın.
        if (string.Equals(route, "login", StringComparison.OrdinalIgnoreCase)) return;

        CurrentView = null;
        _nav.NavigateTo(route);
    }

    [RelayCommand]
    private void Navigate(string route) => _nav.NavigateTo(route);

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;

    /// <summary>
    /// Y-06 — çıxış İKİ addımdır: serverdə ləğv, sonra yerli təmizləmə.
    /// <para>
    /// Sıra vacibdir: əvvəl yerli təmizləsək, <c>IAmbientTenantContext</c> boşalar və
    /// sessiya manageri sətri TAPA BİLMƏZ — yəni serverdəki sətir açıq qalardı.
    /// </para>
    /// <para>
    /// Ləğv sınsa belə yerli çıxış BAŞ VERİR (<c>finally</c>): şəbəkə xətası istifadəçini
    /// proqramın içində saxlamaq üçün səbəb deyil.
    /// </para>
    /// </summary>
    /// <summary>
    /// Serverdə ləğvin gözlənmə həddi.
    ///
    /// <para>
    /// <b>Niyə hədd var:</b> <c>EndAsync</c> şəbəkə çağırışıdır və onun öz taymautu
    /// YOXDUR. Hədsiz gözləsək, pooler doluduqda və ya bağlantı asıldıqda <c>finally</c>
    /// heç vaxt işləməzdi — istifadəçi «Çıxış»ı basar, ekran isə olduğu kimi qalardı.
    /// Bu, sahibin bildirdiyi simptomun məhz özüdür.
    /// </para>
    ///
    /// <para>
    /// 5 saniyə: uğurlu ləğv bu bazada saniyənin altındadır. Hədd aşılsa sətir server
    /// tərəfdə öz müddəti ilə onsuz da sönür — yerli çıxışı ona görə gecikdirmirik.
    /// </para>
    /// </summary>
    private static readonly TimeSpan SignOutRevokeTimeout = TimeSpan.FromSeconds(5);

    [RelayCommand]
    private async Task SignOutAsync()
    {
        try
        {
            if (_sessions is not null)
            {
                using var cts = new CancellationTokenSource(SignOutRevokeTimeout);
                await _sessions.EndAsync(SessionEndReason.UserSignOut, cts.Token).ConfigureAwait(true);
            }
        }
        catch (Exception)
        {
            // ÇIXIŞ ÇÖKMƏMƏLİDİR. Hədd aşıla (`OperationCanceledException`) və ya ləğv
            // çağırışı öz istisnasını ata bilər. Əvvəl heç biri tutulmurdu: `finally`
            // işləyirdi, lakin istisna əmrdən KƏNARA çıxırdı — yəni istifadəçi çıxış
            // edir və eyni anda xəta dialoqu alırdı. Səbəb onsuz da
            // `SessionLifecycleService`-də jurnala yazılır (`SESSION_REVOKE_FAILED`).
        }
        finally
        {
            _actor.SignOut();
            _nav.NavigateTo("login");
        }
    }
}

/// <summary>
/// Yan menyunun bir sətri — həm NAVİQASİYA elementi, həm də QRUP BAŞLIĞI.
///
/// <para>
/// <b>Niyə iki ayrı tip deyil:</b> <c>AppSidebar</c> qəsdən <c>ViewModels</c>-dən asılı
/// deyil (bax <c>AppSidebar.ExtractRoute</c> — route reflection ilə oxunur). İki tip
/// olsaydı, XAML-da tip üzrə şablon seçimi lazım gələr və həmin asılılıq yaranardı.
/// Tək tiplə şablon sadəcə <see cref="IsHeader"/>-ə baxır.
/// </para>
///
/// <para>
/// Başlıq sətrinin <see cref="Route"/>-u BOŞ sətirdir — heç bir real route boş deyil,
/// ona görə «hansı element aktivdir» müqayisəsi başlığa heç vaxt uyğun gəlmir.
/// </para>
/// </summary>
public sealed record NavItem(string Route, string TitleAz, string IconKind)
{
    /// <summary>
    /// Qrup başlığı. İkon GÖRÜNMÜR — başlıq kliklənmir və seçilmir.
    ///
    /// <para>
    /// <b>Niyə boş sətir deyil, <c>None</c>:</b> şablon hər sətir üçün <c>PackIcon</c>
    /// qurur və <c>Kind</c> enum-dur. Boş sətir enum-a çevrilə bilmir, WPF isə hər menyu
    /// qurulmasında «converter failed to convert value ''» yazırdı — menyuda neçə başlıq
    /// varsa, o qədər bağlantı xətası. <c>PackIconKind.None</c> HƏQİQİ üzvdür və heç nə
    /// çəkmir: çevirmə uğurlu olur, görüntü dəyişmir. (İlk cəhddə <c>Blank</c> yazılmışdı —
    /// belə üzv YOXDUR, 13 640 addan biri deyil; xəta yalnız adı dəyişdi.)
    /// Başlıq sətrində ikon onsuz da trigger ilə gizlənir.
    /// </para>
    /// </summary>
    public static NavItem Header(string titleAz) => new(string.Empty, titleAz, "None");

    /// <summary>Bu sətir naviqasiya elementi deyil, qrup başlığıdır.</summary>
    public bool IsHeader => Route.Length == 0;
}
