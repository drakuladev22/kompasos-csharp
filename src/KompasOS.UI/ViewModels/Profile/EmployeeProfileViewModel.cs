using System.Threading;
using KompasOS.Core.Domain.Policies;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Profile;

/// <summary>
/// SPEC v2 Faza 2.8 — İşçi profil paneli (self + admin baxış). Həssas sahələr
/// (məsələn <see cref="EmployeeProfileView.DateOfBirth"/>) icazə yoxdursa
/// <see cref="EmployeeProfileUseCase"/>-də süzülür — UI onları hər halda göstərməyəcək,
/// çünki VM boş dəyəri yalnız «—» ilə render edir.
/// <para>
/// <b>Görmək = səlahiyyət:</b> hər kəs öz profilini görür; başqasının profili üçün
/// <see cref="Permission.CanViewEmployeeReports"/> tələb olunur. Mağaza Meneceri
/// yalnız öz mağazasının işçilərini seçə bilir (UC-də iki-qat yoxlanılır).
/// </para>
/// </summary>
public partial class EmployeeProfileViewModel : ObservableObject
{
    private readonly IBenchmarkMetricProvider _stores;
    private readonly IEmployeeRepository _repo;
    private readonly EmployeeProfileUseCase _profile;
    private readonly UserManagementUseCase _users;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<EmployeeProfileViewModel> _log;

    /// <summary>
    /// Y-18 — PROFİL yükləməsi. Burada köhnəlmiş nəticə ən ağır formadadır: ekranda bir
    /// adamın adı, altında başqasının doğum tarixi/foto/e-poçtu görünə bilərdi — yəni
    /// şəxsi məlumatın səhv şəxsə aid göstərilməsi.
    /// </summary>
    private readonly LoadGeneration _profileLoads = new();

    [ObservableProperty] private EmployeeChoice? _selected;
    [ObservableProperty] private string? _fullName;
    [ObservableProperty] private string? _roleNameAz;
    [ObservableProperty] private string? _storeText;
    [ObservableProperty] private string? _hireDateText;
    [ObservableProperty] private string? _dateOfBirthText;
    [ObservableProperty] private string? _statusText;
    [ObservableProperty] private string? _photoUrl;
    [ObservableProperty] private BitmapImage? _photoPreview;
    [ObservableProperty] private bool _hasPhotoPreview;
    [ObservableProperty] private bool _isSelf;
    [ObservableProperty] private bool _canSeeDateOfBirth;

    /// <summary>
    /// Hesab adı (login) sətri. <c>null</c> — baxanın görmək səlahiyyəti yoxdur və sətir
    /// göstərilmir; qərar <see cref="EmployeeProfileUseCase.BuildViewAsync"/>-dədir.
    /// </summary>
    [ObservableProperty] private string? _accountText;

    /// <summary>
    /// SAXLANILMIŞ ŞƏKLİ EKRANA ÇIXARIR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>PhotoUrl</c> bazadan oxunurdu, amma <c>PhotoPreview</c>-ni
    /// YALNIZ fayl seçimi doldururdu. Nəticədə şəkil yalnız yükləndiyi sessiyada
    /// görünürdü: proqram yenidən açılanda sətir bazada qalır, kartda isə boş ikon
    /// olurdu. Qüsur səssizdir — nə xəta, nə jurnal.
    /// </para>
    ///
    /// <para>
    /// Çevirmə <c>PhotoUrl</c>-in HƏR dəyişməsinə bağlanıb (yükləmə, saxlama, silmə) —
    /// bir yolda unudulma ehtimalı belə qalmasın.
    /// </para>
    /// </summary>
    partial void OnPhotoUrlChanged(string? value)
    {
        var decoded = ProfilePhotoImage.TryDecode(value);
        PhotoPreview = decoded;
        HasPhotoPreview = decoded is not null;
    }

    /// <summary>
    /// «Şəxsi məlumat» kartında göstəriləcək BİR sahə olsun var.
    ///
    /// <para>
    /// Doğum tarixi və bildiriş e-poçtu — hər ikisi icazəyə bağlıdır. İkisi də
    /// gizlənəndə kart tamamilə boş qalırdı və istifadəçi bunu «yüklənmədi» kimi
    /// oxuyurdu. İndi kart bu bayraqla boş halını AÇIQ izah edir.
    /// </para>
    /// </summary>
    public bool HasPersonalDetails => CanSeeDateOfBirth || IsSelf;

    partial void OnIsSelfChanged(bool value) => OnPropertyChanged(nameof(HasPersonalDetails));
    partial void OnCanSeeDateOfBirthChanged(bool value) => OnPropertyChanged(nameof(HasPersonalDetails));

    /// <summary>
    /// Redaktə olunan bildiriş e-poçtu. <b>Yalnız ÖZ profilində</b> doldurulur —
    /// başqasının profilində <see cref="EmployeeProfileUseCase"/> onu <c>null</c> qaytarır
    /// (e-poçt şəxsi əlaqə məlumatıdır, profilə baxmaq icazəsi onu görməyə icazə demək deyil).
    /// </summary>
    [ObservableProperty] private string? _notificationEmail;

    /// <summary>
    /// Yadda saxlanılmış son dəyər — «dəyişiklik varmı?» sualı üçün. Ayrıca saxlanılır ki,
    /// istifadəçi heç nə yazmadan «Saxla» basanda boş yerə yazma və audit sətri yaranmasın.
    /// </summary>
    private string? _savedNotificationEmail;

    /// <summary>«Saxla» düyməsi yalnız öz profilində və dəyər DƏYİŞƏNDƏ aktivdir.</summary>
    public bool CanSaveContact =>
        IsSelf && !IsBusy &&
        !string.Equals(Normalize(NotificationEmail), Normalize(_savedNotificationEmail), StringComparison.Ordinal);

    partial void OnNotificationEmailChanged(string? value) => SaveContactCommand.NotifyCanExecuteChanged();

    private static string? Normalize(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    /// <summary>
    /// Filial ID-sini ada çevirir. Ad mənbəyi <see cref="IBenchmarkMetricProvider"/>-dır —
    /// eyni port işçi siyahısında və köçürmə ekranında da işlənir, yəni ad hər yerdə eynidir.
    /// Sorğu uğursuz olsa profil YENƏ göstərilir (ad ikinci dərəcəli məlumatdır).
    /// </summary>
    private async Task<string> DescribeStoreAsync(Guid? storeId)
    {
        if (storeId is not Guid id) return "Təyin edilməyib";
        try
        {
            var all = await _stores.ActiveStoresAsync(_actor.CurrentScope).ConfigureAwait(true);
            if (all.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)) return name;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "STORE_NAME_UNAVAILABLE store={Store}", id);
        }
        return id.ToString("N")[..8].ToUpperInvariant();
    }
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public EmployeeProfileViewModel(
        IBenchmarkMetricProvider stores,
        IEmployeeRepository repo,
        EmployeeProfileUseCase profile,
        UserManagementUseCase users,
        ICurrentActorContext actor,
        ILogger<EmployeeProfileViewModel> log,
        ISystemLimits? limits = null)
    {
        _limits = limits;
        _stores = stores;
        _repo = repo;
        _profile = profile;
        _users = users;
        _actor = actor;
        _log = log;
    }

    /// <summary>
    /// #54 — <c>MAX_UPLOAD_SIZE_BYTES</c> mənbəyi. Bu ekran öz MÜSTƏQİL <c>5 * 1024 * 1024</c>
    /// sabitini daşıyırdı: sübut şəkilləri üçün hədd dəyişdirilsə belə profil şəkli 5 MB-da
    /// qalırdı, yəni eyni parametrin iki fərqli «həqiqəti» vardı.
    /// </summary>
    private readonly ISystemLimits? _limits;

    /// <summary>Həddi limitlərdən oxuyur; oxunmasa 5 MB-lıq defolt qalır.</summary>
    private async Task<long> ResolveMaxPhotoBytesAsync(CancellationToken ct = default)
    {
        const long fallback = 5L * 1024 * 1024;
        if (_limits is null) return fallback;
        try
        {
            var raw = await _limits
                .GetIntAsync(_actor.CurrentScope, SystemLimitKey.MaxUploadSizeBytes, ct)
                .ConfigureAwait(true);
            // 64 KB – 64 MB: eyni hüdudlar sübut yükləmə yolunda da tətbiq olunur.
            return raw is >= 64 * 1024 and <= 64 * 1024 * 1024 ? raw : fallback;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "PROFILE_PHOTO_LIMIT_FALLBACK");
            return fallback;
        }
    }

    /// <summary>
    /// Ekran açılanda ÖZ profilini yükləyir.
    ///
    /// <para>
    /// <b>2026-09-21 — açılan siyahı GÖTÜRÜLDÜ.</b> Bu metod əvvəl bütün aktiv işçiləri
    /// oxuyub <c>ComboBox</c>-a doldururdu. 100–150 nəfərlik şirkətdə həmin siyahıdan
    /// adam tapmaq praktikada mümkün deyildi — nə axtarış, nə vəzifə/mağaza süzgəci,
    /// nə də kimin kim olduğunu ayırd edən sütun vardı; üstəlik ekran açılan kimi
    /// lazımsız kataloq sorğusu gedirdi.
    /// </para>
    ///
    /// <para>
    /// İndi başqasının profili «İşçilər» siyahısından açılır: orada axtarış, süzgəclər və
    /// sütunlar onsuz da var, sətrə basanda sağdan detal paneli açılır
    /// (<c>EmployeesListViewModel.ShowProfileFor</c>). Bu ekran isə yalnız ÖZ profilidir.
    /// </para>
    /// </summary>
    public Task LoadAsync()
    {
        // Ad burada məlum deyil (kataloq oxunmur) — `LoadProfileAsync` onsuz da düzgün
        // adı profil görünüşündən götürüb `FullName`-ə yazır.
        Selected = new EmployeeChoice(_actor.ActorId, "Mənim profilim");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Paneldə BAŞQA işçini göstərir — «İşçilər» siyahısındakı sətirdən çağırılır.
    ///
    /// <para>
    /// İcazə qapısı BURADA deyil: həqiqi yoxlama <see cref="EmployeeProfileUseCase.BuildViewAsync"/>-dədir
    /// və rədd halında ekran «İcazə yoxdur» yazır. Burada təkrar yoxlamaq qapını
    /// gücləndirmir, yalnız eyni qaydanın ikinci (və köhnələ bilən) nüsxəsini yaradardı.
    /// </para>
    /// </summary>
    public void ShowEmployee(Guid employeeId, string fullName)
        => Selected = new EmployeeChoice(employeeId, fullName);

    partial void OnSelectedChanged(EmployeeChoice? value) => _ = LoadProfileAsync();

    [RelayCommand]
    private async Task LoadProfileAsync()
    {
        var load = _profileLoads.Begin();

        Clear();
        var selected = Selected;
        if (selected is null) return;
        try
        {
            IsBusy = true;
            var subject = await _repo.GetByIdAsync(ScopeTenantId, selected.Id);
            if (subject is null)
            {
                if (!load.IsStale)
                    StatusMessage = "Subject repository-də tapılmadı (in-memory scope boş ola bilər).";
                return;
            }

            var viewer = _actor.ActorId == subject.Id ? subject : SynthActor();
            var view = await _profile.BuildViewAsync(viewer, subject);

            // Y-18: seçim dəyişibsə bu profil BAŞQA işçiyə aiddir. Onu yazsaydıq ekranda
            // bir adamın adı ilə başqasının şəxsi məlumatı görünərdi.
            if (load.IsStale) return;

            FullName = view.FullName;
            RoleNameAz = view.RoleNameAz;
            // Filial ADI, xam GUID fraqmenti YOX. Əvvəl burada «0C479900» kimi sətir
            // görünürdü — istifadəçi üçün mənasız. Ad tapılmasa qısa ID fallback olaraq
            // qalır: boş xana «filialı yoxdur» kimi səhv oxunardı.
            StoreText = await DescribeStoreAsync(view.StoreId).ConfigureAwait(true);
            HireDateText = view.HireDate?.ToString("dd.MM.yyyy") ?? "—";
            DateOfBirthText = view.DateOfBirth?.ToString("dd.MM.yyyy") ?? "—";
            CanSeeDateOfBirth = view.DateOfBirth is not null;
            StatusText = view.IsActive ? "Aktiv" : "Deaktiv";
            PhotoUrl = view.ProfilePhotoUrl;
            IsSelf = view.IsSelf;
            AccountText = view.AccountText;
            NotificationEmail = view.NotificationEmail;
            _savedNotificationEmail = view.NotificationEmail;
            OnPropertyChanged(nameof(CanSaveContact));
            StatusMessage = IsSelf ? "Öz profiliniz." : "Admin baxışı.";
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.LogInformation(ex, "Profil giriş rədd edildi");
            if (!load.IsStale) StatusMessage = "İcazə yoxdur: bu profili görə bilmirsiniz.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Profil yüklənmədi");
            if (!load.IsStale) StatusMessage = "Xəta: log-a baxın.";
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    /// <summary>
    /// Öz bildiriş e-poçtunu yadda saxlayır.
    ///
    /// <para>
    /// <b>Niyə ayrı use-case metodu (<c>UpdateOwnContactAsync</c>), <c>UpdateProfileAsync</c>
    /// deyil:</b> sonuncu <see cref="Permission.CanManageEmployees"/> tələb edir və bu, başqasının
    /// profili üçün doğrudur. Lakin həmin qapı adi işçinin ÖZ e-poçtunu düzəltməsini də
    /// bloklayırdı — səhv ünvana görə aylıq hesabatı heç vaxt almayan işçi onu özü düzəldə
    /// bilmirdi. Yeni yolda icazə bayrağı yox, KİMLİK yoxlanılır.
    /// </para>
    ///
    /// <para>
    /// Ad, mağaza və vəzifə burada DƏYİŞDİRİLMİR — onlar HR/Admin qərarıdır (səbəb
    /// <c>UserManagementUseCase.UpdateOwnContactAsync</c> başlığında).
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveContact))]
    private async Task SaveContactAsync()
    {
        if (!IsSelf || Selected is null) return;

        try
        {
            IsBusy = true;
            var actor = await _repo.GetByIdAsync(ScopeTenantId, _actor.ActorId);
            if (actor is null)
            {
                StatusMessage = "Sessiya işçisi tapılmadı — yenidən daxil olun.";
                return;
            }

            var saved = await _users.UpdateOwnContactAsync(
                ScopeTenantId, actor, _actor.ActorId, NotificationEmail);

            // Domendən QAYIDAN dəyər göstərilir, yazdığımız yox: `SetNotificationEmail`
            // trim edir və boş sətri `null`-a çevirir, yəni ekrandakı mətn bazadakı ilə
            // eyni olmalıdır — əks halda istifadəçi «saxlandı» görüb fərqli dəyər saxlayar.
            NotificationEmail = saved.NotificationEmail;
            _savedNotificationEmail = saved.NotificationEmail;
            OnPropertyChanged(nameof(CanSaveContact));
            StatusMessage = "Bildiriş e-poçtu yadda saxlanıldı.";
        }
        catch (UnauthorizedAccessException ex)
        {
            // Domen mətni OLDUĞU KİMİ göstərilir — orada nə etmək lazım olduğu yazılıb.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Bildiriş e-poçtu saxlanılmadı");
            StatusMessage = UserFacingError.Describe(ex, "Saxlanılmadı");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanSaveContact));
        }
    }

    private void Clear()
    {
        FullName = null; RoleNameAz = null; StoreText = null;
        HireDateText = null; DateOfBirthText = null; StatusText = null;
        PhotoUrl = null; PhotoPreview = null; HasPhotoPreview = false;
        IsSelf = false; CanSeeDateOfBirth = false; AccountText = null;
        NotificationEmail = null; _savedNotificationEmail = null;
    }

    /// <summary>Self-edit foto upload — client-side preview + byte[] hazır.
    /// <b>Qeyd:</b> <see cref="EmployeeProfileUseCase"/>-də hələ
    /// <c>UpdateProfilePhotoAsync</c> yoxdur (Employee.ProfilePhotoUrl private setter,
    /// <see cref="UserManagementUseCase.UpdateProfileAsync"/> URL parametrini alır amma
    /// hazırda no-op edir — bax həmin metod). Bu commit UI-nı hazırlayır və byte[]-i
    /// domenə ötürən portun (foto storage + URL yazımı) yaradılmasını gözləyir.</summary>
    [RelayCommand]
    private async Task ChangePhotoAsync()
    {
        if (!IsSelf)
        {
            KompasDialog.Show("Foto yalnız öz profilində dəyişdirilə bilər.",
                "İcazə", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "Profil şəkli seç",
            Filter = "Şəkillər (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog() != true) return;

        var path = dlg.FileName;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp"))
        {
            KompasDialog.Show("Yalnız .jpg / .png / .webp qəbul olunur.",
                "Yanlış format", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var info = new FileInfo(path);
        var maxBytes = await ResolveMaxPhotoBytesAsync().ConfigureAwait(true);
        if (info.Length > maxBytes)
        {
            KompasDialog.Show(
                $"Fayl ölçüsü {maxBytes / (1024 * 1024)} MB-dan çox ola bilməz "
                + $"(indi {info.Length / 1024} KB).",
                "Çox böyük", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var bytes = await File.ReadAllBytesAsync(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            PhotoPreview = bmp;
            HasPhotoPreview = true;

            // ── ŞƏKLİ KİÇİLDİB `data:` URI KİMİ SAXLA ──
            //
            // Əvvəl bu nöqtədə yalnız ön-baxış göstərilirdi və şəkil HEÇ YERƏ yazılmırdı
            // (səbəb aşağıdakı tarixi qeyddə). İndi yazılır: şəkil kvadrata kəsilib
            // `ThumbnailEdge` ölçüsünə salınır, JPEG-ə çevrilir və `data:image/jpeg;base64,…`
            // kimi `profile_photo_url` sütununa gedir.
            //
            // NİYƏ DATA URI: sütun Supabase Storage üçün nəzərdə tutulmuşdu, lakin tətbiqdə
            // yeganə yükləmə qatı (Drive, miqrasiya 002) cərimə sübutuna bağlıdır və `fines`
            // sətrinə istinad edir. Lokal fayl yolu yazsaydıq şəkil YALNIZ BİR kompüterdə
            // görünərdi — bazada «var», praktikada yox. Data URI-də şəkil sətrin ÖZÜNDƏDİR,
            // ona görə hər cihazda, əlavə infrastruktur olmadan görünür.
            //
            // NİYƏ KİÇİLDİLİR: xam fayl bir neçə MB ola bilər; base64 onu daha da böyüdür.
            // `employees` cədvəli login, siyahı və tabel yollarında oxunur — böyük sətir
            // bütün sistemi yavaşladardı. 256 px avatar üçün kifayətdir.
            var dataUri = BuildThumbnailDataUri(bmp);
            await SavePhotoAsync(dataUri).ConfigureAwait(true);

            // GÖRÜNƏN = SAXLANILAN. Yuxarıda ön-baxış dərhal göstərildi (fayl oxunması
            // gözlənilməsin deyə), lakin saxlama UĞURSUZ olsaydı ekranda bazaya HEÇ VAXT
            // yazılmamış şəkil qalardı — istifadəçi onu «saxlanıldı» kimi oxuyardı.
            // Bu sətir ekranı sətrin FAKTİKİ dəyərinə qaytarır (uğurda thumbnail, xətada
            // köhnə şəkil).
            OnPhotoUrlChanged(PhotoUrl);
            return;

            // PARİTET QEYDİ (TODO deyil): profil şəkli üçün yükləmə qatı Python
            // versiyasında da QƏSDƏN yoxdur — bax `presentation/controllers/profile.py::_on_photo`
            // və `presentation/app.py::_kiosk_photo_notice`. Səbəb orada belə izah olunur:
            // `employees.profile_photo_url` Supabase Storage üçün nəzərdə tutulub, lakin
            // tətbiqdəki yeganə yükləmə qatı (Google Drive, miqrasiya 002) YALNIZ cərimə
            // sübutuna bağlıdır və `fines` sətrinə istinad edir. Lokal fayl yolunu URL kimi
            // yazsaydıq, şəkil yalnız BİR kompüterdə görünərdi — yəni bazada "var" görünüb
            // praktikada olmazdı.
            //
            // Mətn Python-dakı ilə EYNİ saxlanılır (Python-un özü də bunu iki yerdə
            // qəsdən eyniləşdirir): işçi eyni sualın cavabını kioskda və panel profilində
            // fərqli eşitsəydi, birinin nasaz olduğunu düşünərdi.
            //
            // 2026-09-20: YUXARIDAKI QEYD ARTIQ TARİXİDİR. Yükləmə qatının yoxluğu
            // `data:` URI ilə həll olundu (bax yuxarıdakı bloka) — şəkil sətrin özündə
            // saxlanılır, ona görə nə Supabase Storage, nə Drive lazımdır. Mətn qorunub
            // saxlanılır ki, niyə BELƏ həll edildiyi görünsün.
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Foto oxunmadı");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Avatar kənarı (piksel). <b>Root parametri deyil:</b> bu, saxlama formatının öz
    /// ölçüsüdür — Root onu böyütsəydi `employees` sətri şişər və login/siyahı/tabel
    /// yollarının hamısı yavaşlayardı (bax <see cref="Employee.MaxProfilePhotoLength"/>).
    /// </summary>
    private const int ThumbnailEdge = 256;

    /// <summary>
    /// Şəkli MƏRKƏZDƏN kvadrata kəsib <see cref="ThumbnailEdge"/> ölçüsünə salır və
    /// <c>data:image/jpeg;base64,…</c> qaytarır.
    ///
    /// <para>
    /// <b>Niyə mərkəzdən kəsilir, sıxılmır:</b> avatar dairəvi çərçivədə göstərilir;
    /// qeyri-kvadrat şəkli sadəcə miqyaslasaq üz əyilərdi. Kəsmə ilə nisbət qorunur.
    /// </para>
    /// <para>
    /// JPEG seçilib (PNG yox): foto məzmununda PNG 3-5 dəfə böyük çıxır və hədd
    /// <see cref="Employee.MaxProfilePhotoLength"/> tez dolardı.
    /// </para>
    /// </summary>
    private static string BuildThumbnailDataUri(BitmapImage source)
    {
        var edge = Math.Min(source.PixelWidth, source.PixelHeight);
        var cropped = new CroppedBitmap(source, new Int32Rect(
            (source.PixelWidth - edge) / 2, (source.PixelHeight - edge) / 2, edge, edge));

        var scale = (double)ThumbnailEdge / edge;
        var scaled = new TransformedBitmap(cropped, new ScaleTransform(scale, scale));

        var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
        encoder.Frames.Add(BitmapFrame.Create(scaled));

        using var outMs = new MemoryStream();
        encoder.Save(outMs);
        return "data:image/jpeg;base64," + Convert.ToBase64String(outMs.ToArray());
    }

    /// <summary>Şəkli domenə yazır — kimlik yoxlaması və audit orada baş verir.</summary>
    private async Task SavePhotoAsync(string? dataUri)
    {
        try
        {
            var actor = await _repo.GetByIdAsync(ScopeTenantId, _actor.ActorId);
            if (actor is null)
            {
                StatusMessage = "Sessiya işçisi tapılmadı — yenidən daxil olun.";
                return;
            }

            var saved = await _users.UpdateOwnPhotoAsync(
                ScopeTenantId, actor, _actor.ActorId, dataUri);

            // Domendən QAYIDAN dəyər göstərilir — `SaveContactAsync` ilə eyni səbəb.
            PhotoUrl = saved.ProfilePhotoUrl;
            StatusMessage = dataUri is null
                ? "Profil şəkli silindi."
                : $"Profil şəkli yadda saxlanıldı ({dataUri.Length / 1024} KB).";
        }
        catch (UnauthorizedAccessException ex) { StatusMessage = ex.Message; }
        catch (ArgumentException ex)
        {
            // Domen həddi/formatı rədd etdi — mətn istifadəçi üçün yazılıb.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Profil şəkli saxlanılmadı");
            StatusMessage = UserFacingError.Describe(ex, "Saxlanılmadı");
        }
    }

    /// <summary>Profil şəklini silir.</summary>
    [RelayCommand]
    private async Task RemovePhotoAsync()
    {
        if (!IsSelf) return;

        PhotoPreview = null;
        HasPhotoPreview = false;
        await SavePhotoAsync(null).ConfigureAwait(true);

        // Silmə uğursuz olsa şəkil GERİ qayıdır — əks halda ekran «silindi» göstərər,
        // baza isə şəkli saxlamağa davam edərdi (bax `ChangePhotoAsync`-dəki eyni sətir).
        OnPhotoUrlChanged(PhotoUrl);
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        return Employee.ForAuthorization(_actor.ActorId, ScopeTenantId, position);
    }
}

public sealed record EmployeeChoice(Guid Id, string FullName)
{
    public override string ToString() => FullName;
}
