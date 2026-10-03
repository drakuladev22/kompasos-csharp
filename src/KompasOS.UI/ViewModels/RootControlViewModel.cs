using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 6 — Root Control Center. 4 tab, 23 parametr.
/// Hər tab öz <see cref="RootParamCategory"/>-si üçün parametr sətirlərini göstərir.
///
/// <para>
/// <b>ŞİRKƏT (TENANT) SEÇİCİSİ — NİYƏ VAR:</b> <c>kompasos.system_limits</c>-in birincil
/// açarı <c>(tenant_id, limit_key)</c>-dir, yəni HƏR ŞİRKƏTİN öz Root parametrləri var.
/// Vendor bir PC-dən bir neçə şirkətin lisenziyasını idarə edir və vendor Root hesabı
/// konkret şirkətə bağlı DEYİL — <c>ICurrentActorContext.CurrentScope</c> belə halda
/// dev bootstrap-dan gələn TƏSADÜFİ GUID ola bilər. Ona görə bu ekranda scope aktordan
/// YOX, istifadəçinin açıq seçimindən gəlir; seçim yoxdursa yazı bloklanır.
/// </para>
/// </summary>
public partial class RootControlViewModel : ObservableObject
{
    private readonly IRootControlService _service;
    private readonly IRootControlTenantDirectory _tenantDirectory;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<RootControlViewModel> _log;

    /// <summary>
    /// Miqrasiya icraçısı — <b>opsional</b>. Testlər və erkən-boot yolu onsuz qurulur;
    /// verilməsə «Əməliyyatlar» kartındakı düymə açıq şəkildə imtina edir, SÜKUTLA
    /// heç nə etmir yox.
    /// </summary>
    private readonly SqlMigrationRunner? _migrations;

    /// <summary>
    /// Yükləmə nəsli. Şirkət sürətlə dəyişdirilsə köhnə (hələ uçan) yükləmə YENİ şirkətin
    /// ekranına köhnə dəyərləri yaza bilərdi — bu, səhv şirkətə yazma riskidir. Nəsil
    /// nömrəsi uyğun gəlmirsə nəticə atılır. Sahə yalnız UI thread-dən oxunur/yazılır.
    /// </summary>
    private int _loadGeneration;

    /// <summary>Vendor-un idarə etdiyi şirkətlər (ComboBox mənbəyi).</summary>
    public ObservableCollection<TenantOptionViewModel> Tenants { get; } = new();

    /// <summary>
    /// Parametr QRUPLARI — ekran birbaşa buradan qurulur.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> əvvəl dörd SABİT kolleksiya (<c>TimeAccess</c>, <c>Fines</c>,
    /// <c>Face</c>, <c>System</c>) və XAML-də dörd əl ilə yazılmış <c>TabItem</c> var idi.
    /// Kataloqa yeni qrup əlavə etmək hər dəfə həm ViewModel-i, həm XAML-i redaktə etməyi
    /// tələb edirdi — yəni «yeni parametr» işi KOD dəyişikliyinə çevrilirdi. İndi qruplar
    /// kataloqdan hesablanır və ekran onları avtomatik göstərir.
    /// </para>
    /// </summary>
    public ObservableCollection<RootParamGroupViewModel> Groups { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    private bool _isBusy;

    [ObservableProperty] private string? _statusMessage;

    /// <summary>Şirkət siyahısı oxuna bilmədikdə göstərilən AÇIQ səbəb (boş ComboBox-un altında).</summary>
    [ObservableProperty] private string? _tenantLoadError;

    /// <summary>
    /// Şirkət dəyişdirildikdə ləğv edilən saxlanılmamış redaktələr barədə xəbərdarlıq.
    /// <para>
    /// <b>Niyə ayrıca property, <see cref="StatusMessage"/>-in içində deyil:</b> status
    /// dərhal sonra gələn «… yükləndi» mesajı ilə üzərinə yazılır və istifadəçi
    /// dəyişikliklərini itirdiyini HEÇ VAXT görməzdi. Bu sətir növbəti şirkət
    /// dəyişikliyinədək ekranda qalır.
    /// </para>
    /// </summary>
    [ObservableProperty] private string? _discardedEditsNotice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    [NotifyPropertyChangedFor(nameof(HasTenantSelected), nameof(SelectedTenantHeader))]
    private TenantOptionViewModel? _selectedTenant;

    public bool HasTenantSelected => SelectedTenant is not null;

    /// <summary>
    /// Ekranın yuxarısında görünən «hansı şirkəti redaktə edirəm» mətni. Root səhvən
    /// başqa şirkətin cərimə dərəcəsini dəyişməsin deyə həmişə görünən yerdədir.
    /// </summary>
    public string SelectedTenantHeader => SelectedTenant is null
        ? "Şirkət seçilməyib"
        : $"Redaktə edilir: {SelectedTenant.CompanyName}";

    /// <summary>
    /// Şirkət seçimi dəyişəndə başlayan YENİDƏN-YÜKLƏMƏ tapşırığı. Seçim dəyişikliyi
    /// property setter-indən gəldiyi üçün ora <c>await</c> qoymaq mümkün deyil; tapşırıq
    /// burada saxlanılır ki, <see cref="LoadAsync"/> və testlər onu gözləyə bilsin
    /// («fire-and-forget» — amma izlənilən).
    /// </summary>
    public Task PendingReload { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Təsdiq dialoqu (mətn, başlıq) → istifadəçi «Bəli» dedimi.
    /// <para>
    /// <b>Niyə seam:</b> <see cref="MessageBox"/> UI-siz mühitdə (unit test) modal pəncərə
    /// açıb prosesi dondurur. Defolt davranış dəyişmir — yalnız testdə əvəz olunur.
    /// </para>
    /// </summary>
    public Func<string, string, bool> ConfirmDialog { get; set; } = (text, caption) =>
        KompasDialog.Show(text, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            == MessageBoxResult.Yes;

    /// <summary>Xəta dialoqu (mətn, başlıq). Eyni səbəbdən seam-dir.</summary>
    public Action<string, string> ErrorDialog { get; set; } = (text, caption) =>
        KompasDialog.Show(text, caption, MessageBoxButton.OK, MessageBoxImage.Error);

    // TƏHLÜKƏSİZLİK FIX: əvvəl burada `ActorRole = SystemRole.Root` və
    // `ActorId = Guid.NewGuid()` placeholder-ləri vardı və HEÇ VAXT real login-dən
    // doldurulmurdu. Nəticə: (a) SaveAllAsync-dəki Root yoxlaması həmişə keçirdi,
    // (b) audit-ə hər açılışda TƏSADÜFİ GUID + role=ROOT yazılırdı — yəni audit
    // qeydi var idi, amma YALAN idi (CLAUDE.md: "hər manual override immutable
    // audit log-a yazılır" pozuntusu). İndi hər ikisi `_actor`-dan oxunur.
    public SystemRole ActorRole => _actor.ActorRole;
    public Guid ActorId => _actor.ActorId;

    public RootControlViewModel(IRootControlService service,
                                IRootControlTenantDirectory tenantDirectory,
                                ICurrentActorContext actor,
                                ILogger<RootControlViewModel> log,
                                SqlMigrationRunner? migrations = null,
                                ISchemaMigrationStatus? migrationStatus = null)
    {
        _service = service;
        _tenantDirectory = tenantDirectory;
        _actor = actor;
        _log = log;
        _migrations = migrations;
        _migrationStatus = migrationStatus;
        Populate();
    }

    /// <summary>
    /// Shell-in «tətbiq olunmamış miqrasiya» zolağının mənbəyi — tətbiqdən sonra yenilənir ki,
    /// zolaq Root çıxıb-girməyi gözləmədən yox olsun (və ya xəta olubsa qalsın). Opsional:
    /// panel testləri onu qurmur.
    /// </summary>
    private readonly ISchemaMigrationStatus? _migrationStatus;

    // ─────────────── ƏMƏLİYYATLAR (#32/#74, #73) ───────────────

    /// <summary>Əməliyyat nəticəsi — parametr statusundan AYRI sətir.</summary>
    [ObservableProperty] private string? _operationsMessage;

    /// <summary>
    /// Miqrasiyaları paneldən tətbiq edir (#32, #74).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> `--apply-migrations` CLI rejimi vardı, lakin quraşdırıcı onu
    /// çağırmırdı və UI-də düymə YOX idi. Paketlə gedən təlimat isə müştəriyə beş faylı
    /// Supabase SQL Editor-da ƏL İLƏ icra etməyi deyirdi — qeyri-texniki alıcı üçün
    /// praktiki olaraq keçilməz addım. Üstəlik tətbiq olunmadığı istifadəçiyə heç yerdə
    /// görünmürdü.
    /// </para>
    ///
    /// <para>
    /// İcraçı təkrar çağırışa DAVAMLIDIR: artıq tətbiq olunmuş fayllar atlanır
    /// (`kompasos.schema_migrations` reyestri).
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task ApplyMigrationsAsync()
    {
        if (_migrations is null)
        {
            OperationsMessage = "Miqrasiya icraçısı bu qurğuda mövcud deyil.";
            return;
        }

        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "migrations");
        if (!System.IO.Directory.Exists(dir))
        {
            OperationsMessage = $"Miqrasiya qovluğu tapılmadı: {dir}";
            return;
        }

        try
        {
            IsBusy = true;
            OperationsMessage = "Miqrasiyalar tətbiq olunur…";

            var results = await _migrations.ApplyAllAsync(dir).ConfigureAwait(true);
            var applied = results.Count(r => r.Applied);
            var skipped = results.Count(r => r.Skipped);
            var failed = results.FirstOrDefault(r => r.Error is not null);

            // Uğursuzluq SÜKUTLA udulmur — hansı faylda dayandığı yazılır.
            OperationsMessage = failed is not null
                ? $"DAYANDI: {failed.FileName} — {failed.Error}"
                : $"Tamamlandı: {applied} tətbiq olundu, {skipped} artıq mövcud idi.";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ROOT_APPLY_MIGRATIONS_FAILED");
            OperationsMessage = $"Xəta: {ex.GetType().Name} — jurnala baxın.";
        }
        finally { IsBusy = false; }

        // Uğurda da, xətada da: yarımçıq tətbiqdən sonra zolaq QALAN faylları göstərməlidir.
        if (_migrationStatus is not null)
            await _migrationStatus.RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Tətbiq loglarını açır (#73).
    ///
    /// <para>
    /// Əvvəl loglara yeganə yol Bərpa ekranından qovluğu Explorer-də açmaq idi —
    /// Root panelində isə heç bir iz yox idi.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void OpenLogs()
    {
        var dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KompasOS", "logs");

        if (!System.IO.Directory.Exists(dir))
        {
            OperationsMessage = $"Log qovluğu hələ yoxdur: {dir}";
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
            OperationsMessage = $"Açıldı: {dir}";
        }
        catch (Exception ex)
        {
            // Shell assosiasiyası yoxdursa/siyasət bloklayırsa düymə SƏSSİZ qalmamalıdır.
            _log.LogError(ex, "ROOT_OPEN_LOGS_FAILED");
            OperationsMessage = UserFacingError.Describe(ex, "Açıla bilmədi");
        }
    }

    /// <summary>
    /// Qrupları KATALOQDAN qurur. Boş qrup göstərilmir — istifadəçiyə boş tab vermək
    /// «burada nəsə itib» təəssüratı yaradır.
    /// </summary>
    private void Populate()
    {
        Groups.Clear();
        // «Texniki» həmişə SONDA: sahibkarın gündəlik işi deyil. Sonradan əlavə olunan kateqoriya
        // (məs. «Satış xalları», 2026-09-28) enum dəyəri böyük olduğu üçün ondan sonra düşərdi.
        foreach (RootParamCategory cat in Enum.GetValues<RootParamCategory>()
                     .OrderBy(c => c == RootParamCategory.Advanced ? 1 : 0))
        {
            var descriptors = RootControlCatalog.ByCategory(cat);
            if (descriptors.Count == 0) continue;

            var group = new RootParamGroupViewModel(cat, TitleFor(cat));
            foreach (var d in descriptors)
            {
                var row = new RootParamRowViewModel(d);
                // Sətir dəyişəndə üst kartlar dərhal yenilənir — «3 dəyişiklik gözləyir»
                // yazısı yalnız yadda saxlayandan sonra görünsəydi, faydası olmazdı.
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(RootParamRowViewModel.IsDirty)
                        or nameof(RootParamRowViewModel.HasValidationError))
                        RefreshCounters();
                };
                group.Rows.Add(row);
            }
            Groups.Add(group);
        }
    }

    /// <summary>Qrupun ekran başlığı. Enum adı istifadəçiyə göstərilməz.</summary>
    private static string TitleFor(RootParamCategory cat) => cat switch
    {
        RootParamCategory.TimeAndAccess => "Vaxt & Giriş",
        RootParamCategory.Fines => "Cərimə",
        RootParamCategory.LeavesAndBreaks => "İcazə & Fasilə",
        RootParamCategory.AnnualLeave => "İllik məzuniyyət",
        RootParamCategory.ShiftsAndLabor => "Növbə & Əmək normaları",
        RootParamCategory.FaceRecognition => "Üz tanıma",
        RootParamCategory.Analytics => "Analitika & Hesabat",
        RootParamCategory.SystemAndLicense => "Sistem & Lisenziya",
        RootParamCategory.Advanced => "Texniki",
        RootParamCategory.SalesPoints => "Satış xalları & Hədiyyə",
        _ => cat.ToString(),
    };

    /// <summary>
    /// Axtarış mətni — 86 parametr arasında lazım olanı tapmaq üçün. Başlıqda VƏ açarda
    /// axtarır: operator «cərimə» yazır, developer isə birbaşa açar adını.
    /// </summary>
    [ObservableProperty] private string? _searchText;

    partial void OnSearchTextChanged(string? value) => ApplyFilter(value);

    private void ApplyFilter(string? text)
    {
        var q = (text ?? string.Empty).Trim();
        foreach (var g in Groups)
        {
            var visible = 0;
            foreach (var row in g.Rows)
            {
                row.IsVisible = q.Length == 0
                    || row.TitleAz.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || row.Key.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (row.IsVisible) visible++;
            }
            // Uyğun sətri olmayan qrup gizlənir — boş tab-lar arasında gəzmək mənasızdır.
            g.IsVisible = visible > 0;
            g.MatchCount = visible;
        }
    }

    /// <summary>
    /// Ekran açılanda: əvvəl şirkət siyahısı, sonra (seçim varsa) həmin şirkətin dəyərləri.
    /// </summary>
    public async Task LoadAsync()
    {
        await LoadTenantsAsync().ConfigureAwait(true);
        // Tək şirkət avtomatik seçildisə, seçim hadisəsi artıq yükləməni başladıb —
        // ikinci dəfə oxumuruq, sadəcə gözləyirik.
        await PendingReload.ConfigureAwait(true);
    }

    // ─────────────────────────── şirkət siyahısı ───────────────────────────

    /// <summary>
    /// Şirkət siyahısını oxuyur. Tək şirkət varsa avtomatik seçilir (adi hal — əlavə
    /// klik lazım deyil). Siyahı boşdursa və ya oxuna bilmirsə səbəb AÇIQ yazılır;
    /// sükutla boş ComboBox qalmır.
    /// </summary>
    [RelayCommand]
    public async Task LoadTenantsAsync()
    {
        // Seçim siyahı yenidən qurulanda itməsin (ComboBox ItemsSource təmizlənəndə
        // SelectedItem-i null edir) — ID-yə görə bərpa edirik.
        var previouslySelectedId = SelectedTenant?.TenantId;

        try
        {
            IsBusy = true;
            TenantLoadError = null;
            StatusMessage = "Şirkət siyahısı oxunur…";

            var rows = await _tenantDirectory.ListAsync().ConfigureAwait(true);

            Tenants.Clear();
            foreach (var (tenantId, companyName, status) in rows)
                Tenants.Add(new TenantOptionViewModel(tenantId, companyName, status));

            if (Tenants.Count == 0)
            {
                // CƏDVƏL ADI DÜZƏLDİLDİ: mesaj `kompasos.tenants` deyirdi, belə cədvəl
                // MÖVCUD DEYİL (bax SupabaseRootControlTenantDirectory başlığı — reyestr
                // `vendor.tenants`-dadır). Operator boş siyahını görüb səhv sxemdə axtarardı.
                TenantLoadError =
                // Sxem adı (`vendor.tenants`) İSTİFADƏÇİ mətnindən çıxarıldı: o, bazanın
                // daxili quruluşudur. Səbəb biznes dilində yazılır, texniki detal jurnalda qalır.
                    "Heç bir şirkət tapılmadı — şirkət reyestri boşdur. " +
                    "Root parametrləri şirkət olmadan dəyişdirilə bilməz.";
                StatusMessage = TenantLoadError;
                return;
            }

            if (previouslySelectedId is Guid keep)
                SelectedTenant = Tenants.FirstOrDefault(t => t.TenantId == keep);

            // Tək şirkət → avtomatik seç. Bu, seçim hadisəsini və dəyər yükləməsini işə salır.
            if (SelectedTenant is null && Tenants.Count == 1)
                SelectedTenant = Tenants[0];

            if (SelectedTenant is null)
                StatusMessage = $"{Tenants.Count} şirkət tapıldı — dəyərləri görmək üçün şirkət seçin.";
        }
        catch (InvalidOperationException ex)
        {
            // Portun AÇIQ diaqnozu (DSN yoxdur, cədvəl yoxdur, RLS icazəsi yoxdur) —
            // mətn istifadəçi üçün yazılıb, generik «Xəta» ilə əvəz etmirik.
            _log.LogWarning(ex, "Root Control şirkət siyahısı oxunmadı");
            Tenants.Clear();
            TenantLoadError = ex.Message;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Root Control şirkət siyahısı — gözlənilməz xəta");
            Tenants.Clear();
            TenantLoadError = UserFacingError.Describe(ex, "Şirkət siyahısı oxuna bilmədi");
            StatusMessage = TenantLoadError;
        }
        finally
        {
            // Avtoseçim dəyər yükləməsini başladıbsa spinner sönməsin — hələ oxunur.
            if (PendingReload.IsCompleted) IsBusy = false;
        }
    }

    partial void OnSelectedTenantChanged(TenantOptionViewModel? value)
    {
        // KRİTİK: köhnə şirkətin dəyərləri ekranda BİR AN BELƏ qalmamalıdır — istifadəçi
        // onları yeni şirkətin dəyəri sanıb «yadda saxla» basa bilər. Sıfırlama
        // sinxrondur (yükləmə await-dən əvvəl).
        var discardedEdits = ResetRowsToDefaults();
        DiscardedEditsNotice = discardedEdits > 0
            ? $"Diqqət: şirkət dəyişdirildi — {discardedEdits} saxlanılmamış dəyişiklik ləğv edildi."
            : null;

        if (value is null)
        {
            StatusMessage = "Şirkət seçilməyib — dəyərlər göstərilmir.";
            return;
        }

        StatusMessage = $"«{value.CompanyName}» yüklənir…";

        PendingReload = LoadValuesAsync(value, ++_loadGeneration);
    }

    /// <summary>
    /// Bütün sətirləri kataloq defoltuna qaytarır. Geriyə: neçə saxlanılmamış dəyişikliyin
    /// ləğv edildiyi (istifadəçiyə deyilir, sükutla atılmır).
    /// </summary>
    private int ResetRowsToDefaults()
    {
        var discarded = 0;
        foreach (var row in AllRows())
        {
            if (row.IsDirty) discarded++;
            row.CurrentValue = row.Descriptor.DefaultRaw;
            row.PendingValue = row.Descriptor.DefaultRaw;
            row.IsDirty = false;
        }
        return discarded;
    }

    /// <summary>
    /// Seçilmiş şirkətin parametrlərini oxuyur. Fire-and-forget çağırıldığı üçün BÜTÜN
    /// istisnalar burada tutulur — tutulmamış istisna arxa planda tətbiqi sındırardı.
    /// </summary>
    private async Task LoadValuesAsync(TenantOptionViewModel tenant, int generation)
    {
        try
        {
            IsBusy = true;
            var rows = AllRows().ToList();

            // BİR oxu — əvvəl hər parametr ayrıca sorğu idi (~130 ardıcıl gediş-gəliş, uzaq
            // pooler-lə ~20 s «Yüklənir»; canlı QA 2026-10-03). ConfigureAwait(true) — sətirlərə
            // yazı UI thread-də qalmalıdır (binding; arxa thread-dən yazmaq crash mənbəyidir).
            var values = await _service.GetManyAsync(
                tenant.Scope, rows.Select(r => r.Descriptor.Key).ToList()).ConfigureAwait(true);

            // Bu yükləmə köhnəlibsə (istifadəçi artıq başqa şirkət seçib) nəticəni ATIRIQ.
            if (generation != _loadGeneration) return;

            foreach (var row in rows)
            {
                row.CurrentValue = values.TryGetValue(row.Descriptor.Key, out var v) && v is not null
                    ? v
                    : row.Descriptor.DefaultRaw;
                row.PendingValue = row.CurrentValue;
                row.IsDirty = false;
            }

            if (generation != _loadGeneration) return;
            StatusMessage = $"«{tenant.CompanyName}» — {AllRows().Count()} parametr yükləndi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Root Control yükləmə xətası (tenant {Tenant})", tenant.TenantId);
            if (generation == _loadGeneration)
                StatusMessage = $"«{tenant.CompanyName}» dəyərləri oxunmadı: {UserFacingError.Describe(ex)}";
        }
        finally
        {
            if (generation == _loadGeneration) IsBusy = false;
        }
    }

    // ─────────────────────────── yadda saxlama ───────────────────────────

    private bool CanSaveAll() => !IsBusy && SelectedTenant is not null;

    [RelayCommand(CanExecute = nameof(CanSaveAll))]
    private async Task SaveAllAsync()
    {
        // Fail-closed: autentikasiya olunmamış aktor (IsAuthenticated=false halında
        // CurrentActorContext.ActorRole defolt olaraq Root qalır!) buraya düşməməlidir.
        //
        // Y-21: üç şərt BİR atomik surətdən oxunur. Ayrı-ayrı oxunuşlarda çıxış (SignOut)
        // ilə yarışda «IsAuthenticated=true + defolt Root rolu» birləşməsi yarana bilərdi —
        // yəni sistem limitlərini yazan qapı məhz ən pis anda AÇILARDI. Loq sətri də eyni
        // surətdən yazılır ki, rədd səbəbi sonradan izah oluna bilsin.
        var session = _actor.Snapshot;
        if (!session.IsAuthenticated || session.ActorRole != SystemRole.Root || session.ActorId == Guid.Empty)
        {
            StatusMessage = "Yalnız Root dəyişə bilər. («Sistem limitləri və Feature Toggle» = ROOT_ONLY)";
            _log.LogWarning("ROOT_CONTROL_SAVE_DENIED authenticated={Auth} role={Role} actorId={Id}",
                session.IsAuthenticated, session.ActorRole, session.ActorId);
            return;
        }

        // Şirkət seçilməyibsə yazı BLOKLANIR. Düymə onsuz da deaktivdir (CanSaveAll),
        // amma komanda birbaşa da çağırıla bilər — qapı burada da var (fail-closed).
        var tenant = SelectedTenant;
        if (tenant is null)
        {
            StatusMessage = Tenants.Count == 0
                ? "Yadda saxlanmadı: şirkət seçilməyib — siyahı boşdur. " + (TenantLoadError ?? "")
                : "Yadda saxlanmadı: əvvəlcə şirkət seçin — hər şirkətin öz Root parametrləri var " +
                  "və hansına yazılacağı təxmin edilə bilməz.";
            _log.LogWarning("ROOT_CONTROL_SAVE_DENIED səbəb=tenant_seçilməyib tenantCount={Count}", Tenants.Count);
            return;
        }

        try
        {
            IsBusy = true;
            var dirty = AllRows().Where(r => r.IsDirty).ToList();
            if (dirty.Count == 0)
            {
                StatusMessage = "Dəyişiklik yoxdur.";
                return;
            }

            // ── VALİDASİYA — YAZMADAN ƏVVƏL, HAMISI BİRDƏN ───────────────────────
            //
            // <b>Nə sınmışdı:</b> kataloq hər parametr üçün Min/Max daşıyırdı, lakin onları
            // HEÇ KİM yoxlamırdı — nə bu ekran, nə `SupabaseRootControlService.SetAsync`.
            // Yəni Root `PIN_MAX_FAILED_ATTEMPTS = 0` yaza bilirdi və bundan sonra HEÇ KİM
            // giriş edə bilmirdi; səhv isə yalnız istifadəçi şikayət edəndə üzə çıxırdı.
            //
            // <b>Niyə hamısı birdən yoxlanılır:</b> ilk səhvdə dayansaydıq, operator
            // düzəldib yenidən basar, ikinci səhvi görər — 5 səhv = 5 dövr. İndi hamısı
            // bir dəfəyə göstərilir.
            //
            // <b>Niyə heç biri yazılmır:</b> yarısı yazılıb yarısı yazılmasa, sistem
            // bir-birinə zidd konfiqurasiya ilə qalardı (məs. min > max).
            var invalid = dirty
                .Select(r => (Row: r, Error: r.Descriptor.Validate(r.PendingValue)))
                .Where(x => x.Error is not null)
                .ToList();

            if (invalid.Count > 0)
            {
                var detail = string.Join(
                    Environment.NewLine,
                    invalid.Select(x => $"  • {x.Row.TitleAz}: {x.Error}"));

                StatusMessage = $"{invalid.Count} dəyər düzgün deyil — heç nə yazılmadı.";
                ErrorDialog(
                    $"Aşağıdakı dəyərlər qəbul edilmədi. HEÇ BİR parametr yazılmadı:{Environment.NewLine}{Environment.NewLine}{detail}",
                    "Dəyərləri yoxlayın");
                return;
            }

            // Kritik: sistem-səviyyəli parametr dəyişikliyi üçün təsdiq tələb olunur.
            // Təsdiq mətnində ŞİRKƏT ADI var — səhv şirkətə yazmağın son qoruyucusu.
            var preview = string.Join("\n", dirty.Take(6).Select(r => $"  • {r.TitleAz} ({r.Key})"));
            if (dirty.Count > 6) preview += $"\n  …və {dirty.Count - 6} əlavə.";
            var confirmed = ConfirmDialog(
                $"ŞİRKƏT: {tenant.CompanyName}\n\n{dirty.Count} sistem parametrini dəyişdirmək üzrəsiniz:\n\n{preview}\n\nDavam edilsin?",
                "Root parametr dəyişikliyini təsdiqlə");
            if (!confirmed)
            {
                StatusMessage = "Ləğv edildi.";
                return;
            }

            var saved = 0;
            var failed = new List<string>();
            foreach (var row in dirty)
            {
                // Scope AKTORDAN yox, SEÇİMDƏN gəlir: vendor Root hesabının scope-u
                // konkret şirkəti göstərmir (`SetAsync` onu istisna ilə rədd edir).
                if (await _service.SetAsync(tenant.Scope, row.Descriptor.Key,
                                            row.PendingValue ?? "", ActorId, ActorRole).ConfigureAwait(true))
                {
                    row.CurrentValue = row.PendingValue;
                    row.IsDirty = false;
                    saved++;
                }
                else
                {
                    // Sükutla udmuruq — hansı parametrin yazılmadığı deyilir.
                    failed.Add(row.TitleAz);
                }
            }

            StatusMessage = failed.Count == 0
                ? $"«{tenant.CompanyName}» — {saved}/{dirty.Count} parametr yadda saxlanıldı."
                : $"«{tenant.CompanyName}» — {saved}/{dirty.Count} saxlanıldı. " +
                  $"Saxlanılmayan: {string.Join(", ", failed)} — log-a baxın.";
        }
        catch (InvalidOperationException ex)
        {
            // Servisin AÇIQ diaqnozları (tenant seçilməyib, sxem uyğunsuzdur və s.) —
            // mətn artıq istifadəçi üçün yazılıb, generik «Xəta» ilə əvəz etmirik.
            _log.LogWarning(ex, "Root Control yadda saxlama bloklandı");
            StatusMessage = ex.Message;
            ErrorDialog(ex.Message, "Yadda saxlamaq mümkün olmadı");
        }
        catch (Exception ex)
        {
            // Əvvəl bu metodda catch YOX idi — DB xətası tutulmamış istisna kimi çıxırdı.
            _log.LogError(ex, "Root Control yadda saxlama xətası");
            StatusMessage = "Yadda saxlanmadı — log-a baxın.";
            ErrorDialog(UserFacingError.Describe(ex), "Yadda saxlamaq mümkün olmadı");
        }
        finally { IsBusy = false; }
    }

    private IEnumerable<RootParamRowViewModel> AllRows()
    {
        foreach (var g in Groups)
            foreach (var r in g.Rows)
                yield return r;
    }

    /// <summary>
    /// Bir qrupun sətirləri — testlər və diaqnostika üçün. Ekran <see cref="Groups"/>-dan
    /// istifadə edir.
    /// </summary>
    public IEnumerable<RootParamRowViewModel> RowsOf(RootParamCategory category)
        => Groups.Where(g => g.Category == category).SelectMany(g => g.Rows);

    // ───────────────── üst kartlardakı sayğaclar ─────────────────
    //
    // Əvvəl kartlar dörd SABİT kateqoriyanın sətir sayını göstərirdi («Cərimə: 6») —
    // bu, operatora heç nə demirdi, çünki rəqəm heç vaxt dəyişmirdi. İndi kartlar
    // VƏZİYYƏTİ göstərir: nə qədər parametr idarə olunur, neçəsi yazılmamışdır,
    // neçəsi səhvdir.

    /// <summary>Paneldən idarə oluna bilən parametrlərin ÜMUMİ sayı.</summary>
    public int TotalParameterCount => Groups.Sum(g => g.Rows.Count);

    /// <summary>Bölmə (tab) sayı.</summary>
    public int GroupCount => Groups.Count;

    /// <summary>Dəyişdirilmiş, lakin hələ yazılmamış sətir sayı.</summary>
    public int DirtyCount => AllRows().Count(r => r.IsDirty);

    /// <summary>Hazırda səhv dəyər daşıyan sətir sayı — yazma bloklanır.</summary>
    public int InvalidCount => AllRows().Count(r => r.HasValidationError);

    /// <summary>
    /// Sayğacları yeniləyir. Sətir dəyişikliyi <see cref="RootParamRowViewModel"/>-dən
    /// gəldiyi üçün mərkəzi bir nöqtədən xəbər verilir.
    /// </summary>
    private void RefreshCounters()
    {
        OnPropertyChanged(nameof(TotalParameterCount));
        OnPropertyChanged(nameof(GroupCount));
        OnPropertyChanged(nameof(DirtyCount));
        OnPropertyChanged(nameof(InvalidCount));
    }
}

/// <summary>
/// ComboBox sətri: bir şirkət. <see cref="IRootControlTenantDirectory"/> tuple qaytarır —
/// tuple sahələri FIELD olduğu üçün XAML-də bind olunmur; bu tip həmin körpüdür.
/// </summary>
public sealed class TenantOptionViewModel
{
    /// <summary>
    /// ⚠️ Bu, <c>vendor.tenants.tenant_id</c>-dir, cədvəlin <c>id</c> sütunu YOX —
    /// <c>system_limits.tenant_id</c> və RLS scope məhz bununla uyğunlaşır.
    /// </summary>
    public Guid TenantId { get; }

    public string CompanyName { get; }

    /// <summary>DB-dəki xam status mətni (ACTIVE / SUSPENDED / …).</summary>
    public string Status { get; }

    /// <summary>Hazır scope — hər çağırışda yenidən yaratmırıq, `Create` validasiyası bir dəfə işləyir.</summary>
    public TenantScope Scope { get; }

    /// <summary>Status pill-i üçün Azərbaycanca qısa etiket.</summary>
    public string StatusLabel => Status.ToUpperInvariant() switch
    {
        "ACTIVE" or "AKTIV" => "Aktiv",
        "SUSPENDED" or "DAYANDIRILIB" => "Dayandırılıb",
        "EXPIRED" or "BITIB" => "Vaxtı bitib",
        "TRIAL" => "Sınaq",
        "" => "Naməlum",
        _ => Status,
    };

    /// <summary>
    /// Status pill-inin rəngi. Dayandırılmış şirkəti YAŞIL «Aktiv» kimi göstərmək
    /// istifadəçini çaşdırardı — rəng statusdan hesablanır, XAML-də sabit yazılmır.
    /// </summary>
    public Controls.HaulixShell.StatusKind StatusKind => Status.ToUpperInvariant() switch
    {
        "ACTIVE" or "AKTIV" => Controls.HaulixShell.StatusKind.Aktiv,
        "TRIAL" => Controls.HaulixShell.StatusKind.Gözləmə,
        "SUSPENDED" or "DAYANDIRILIB" or "EXPIRED" or "BITIB" => Controls.HaulixShell.StatusKind.Problem,
        _ => Controls.HaulixShell.StatusKind.Məlumat,
    };

    public string DisplayName => $"{CompanyName} — {StatusLabel}";

    public TenantOptionViewModel(Guid tenantId, string companyName, string status)
    {
        // TenantScope.Create Guid.Empty və Root sentinel-i rədd edir — səhv sətir buradaca
        // AÇIQ istisna verir, «hansısa şirkət» kimi sükutla keçmir.
        Scope = TenantScope.Create(tenantId);
        TenantId = tenantId;
        CompanyName = string.IsNullOrWhiteSpace(companyName) ? "(adsız şirkət)" : companyName;
        Status = status ?? "";
    }

    public override string ToString() => DisplayName;
}

public partial class RootParamRowViewModel : ObservableObject
{
    public RootParameterDescriptor Descriptor { get; }
    public string Key => Descriptor.Key;
    public string TitleAz => Descriptor.TitleAz;
    public string Type => Descriptor.Type.ToString();

    /// <summary>
    /// K-21 — bu parametrin dəyişdirilməsi HƏQİQƏTƏN nəticə verirmi?
    ///
    /// <para>
    /// <b>Nə dəyişdi:</b> əvvəl kataloqda kodun oxumadığı açarlar var idi və bu bayraq
    /// onları ekranda işarələyirdi. İndi <c>RootCatalogMatchesWiredLimitsTests</c> qapısı
    /// belə açarın kataloqa DÜŞMƏSİNƏ imkan vermir — yəni bayraq normal halda HƏMİŞƏ
    /// <c>true</c> olmalıdır. Saxlanılır, çünki o, qapının ikinci qatıdır: qapı testi
    /// nədənsə söndürülsə, səhv ən azı ekranda görünəcək.
    /// </para>
    /// <para>
    /// <b>İki oxu mexanizmi:</b> parametrlərin əksəriyyəti <c>ISystemLimits</c>-dən,
    /// bir neçəsi isə birbaşa <c>IRootControlService</c>-dən oxunur (bax
    /// <see cref="RootControlCatalog.ReadViaRootControlService"/>). Yalnız birincisinə
    /// baxsaydıq, ikinci qrupa YANLIŞ «qoşulmayıb» xəbərdarlığı yazardıq.
    /// </para>
    /// </summary>
    public bool IsWired => RootControlCatalog.IsReadByCode(Descriptor.Key);

    /// <summary>Qoşulu olmayan parametr üçün izah — ToolTip-də göstərilir.</summary>
    public string? NotWiredNoticeAz => IsWired
        ? null
        : "Bu parametr hələ heç bir funksiyaya qoşulmayıb — dəyər saxlanılır, lakin " +
          "hazırda təsir göstərmir.";

    /// <summary>Parametrin nəyə təsir etdiyi — dəyərin altında göstərilir.</summary>
    public string? HelpAz => Descriptor.HelpAz;

    /// <summary>İcazə verilən aralıq — «3–20» kimi; hüdud yoxdursa boş.</summary>
    public string? RangeAz => (Descriptor.MinValue, Descriptor.MaxValue) switch
    {
        (null, null) => null,
        (var min, null) => $"min {min}",
        (null, var max) => $"maks {max}",
        var (min, max) => $"{min} – {max}",
    };

    /// <summary>
    /// Axtarış süzgəcindən keçirmi. Sətir SİLİNMİR, yalnız gizlədilir — silinsəydi,
    /// yazılmamış dəyişikliklər süzgəc dəyişəndə itərdi.
    /// </summary>
    [ObservableProperty] private bool _isVisible = true;

    /// <summary>Daxil edilmiş dəyərin səhvi (yoxdursa <c>null</c>) — sətrin altında qırmızı.</summary>
    public string? ValidationErrorAz => Descriptor.Validate(PendingValue);

    public bool HasValidationError => ValidationErrorAz is not null;

    /// <summary>Enum tipi üçün seçim variantları (CSV-dən split olunur).</summary>
    public IReadOnlyList<string>? EnumOptions => Descriptor.EnumOptionsCsv?.Split(',', StringSplitOptions.RemoveEmptyEntries);

    [ObservableProperty] private string? _currentValue;
    [ObservableProperty] private string? _pendingValue;
    [ObservableProperty] private bool _isDirty;

    public RootParamRowViewModel(RootParameterDescriptor d)
    {
        Descriptor = d;
        CurrentValue = d.DefaultRaw;
        PendingValue = d.DefaultRaw;
    }

    partial void OnPendingValueChanged(string? value)
    {
        IsDirty = value != CurrentValue;
        // Səhv YAZMA anında deyil, YAZARKƏN görünür — operator düyməyə basıb geri
        // qayıtmaqdansa dərhal düzəldir.
        OnPropertyChanged(nameof(ValidationErrorAz));
        OnPropertyChanged(nameof(HasValidationError));
    }
}

/// <summary>
/// Bir parametr QRUPU (ekranda bir tab).
/// <para>
/// Qruplar kataloqdan hesablanır — bax <c>RootControlViewModel.Populate</c>. Ayrıca sinif
/// olması ekranın <c>TabControl.ItemsSource</c> ilə data-driven qurulmasına imkan verir,
/// yəni yeni qrup XAML dəyişikliyi tələb etmir.
/// </para>
/// </summary>
public partial class RootParamGroupViewModel : ObservableObject
{
    public RootParamGroupViewModel(RootParamCategory category, string titleAz)
    {
        Category = category;
        TitleAz = titleAz;
    }

    public RootParamCategory Category { get; }
    public string TitleAz { get; }
    public ObservableCollection<RootParamRowViewModel> Rows { get; } = new();

    /// <summary>Axtarışda uyğun sətri olmayan qrup gizlənir.</summary>
    [ObservableProperty] private bool _isVisible = true;

    /// <summary>Axtarışa uyğun sətir sayı — tab başlığında göstərilir.</summary>
    [ObservableProperty] private int _matchCount;

    /// <summary>Tab başlığı: «Cərimə (6)».</summary>
    public string HeaderAz => $"{TitleAz} ({(MatchCount > 0 ? MatchCount : Rows.Count)})";

    partial void OnMatchCountChanged(int value) => OnPropertyChanged(nameof(HeaderAz));
}
