using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 6 FAZA 2 — Gizli bərpa ekranı (Ctrl+Shift+K).
/// Bölmə 1 istifadəçi mesajı, Bölmə 2 Root diaqnostikası, Bölmə 3 bağlantı quraşdırması.
///
/// <para>
/// <b>Bölmə 3 niyə əlavə edildi (blocker #13).</b> Postgres DSN-i və hash pepper-i yazmağın
/// YEGANƏ yolu <c>--onboard-config</c> CLI rejimi idi: terminal aç → dörd mühit dəyişəni
/// təyin et → <c>.exe</c>-ni arqumentlə işə sal → <c>onboard.log</c> faylını oxu. Setup.exe
/// alan müştəri üçün bu, praktiki olaraq keçilməz addımdır — proqram açılır, «Konfiqurasiya
/// faylı yoxdur» deyir və orada dayanır. İndi eyni servis
/// (<see cref="IOnboardingConfigService"/>) bu ekrandan çağırılır.
/// </para>
///
/// <para>
/// <b>Niyə məhz Bərpa ekranı:</b> o, giriş TƏLƏB ETMİR (pre-auth route) — bu vacibdir,
/// çünki bağlantı qurulmayanda heç kim login edə bilmir, yəni «əvvəlcə daxil ol» tələb edən
/// hər hansı yer bu problemi HƏLL EDƏ BİLMƏZ.
/// </para>
///
/// <para>
/// <b>Təhlükəsizlik qapısı — <see cref="IsSetupAllowed"/>.</b> Panel yalnız sistem
/// HƏQİQƏTƏN sınıq olanda açılır (config yoxdur, DSN yoxdur, bağlantı alınmır və ya tenant
/// təyin edilməyib). Sağlam quraşdırmada pre-auth ekrandan DSN-i dəyişmək icazəli olsaydı,
/// maşına fiziki çıxışı olan şəxs tətbiqi ÖZ bazasına yönləndirə bilərdi. Sağlam sistemdə
/// bazanı dəyişmək üçün autentifikasiya tələb edən «DB Keçidi» ekranı var.
/// </para>
///
/// <para>
/// <b>Bölmə 4 — nüsxədən bərpa (2026-09-28).</b> Ehtiyat nüsxə məhz əsas baza sıradan çıxanda
/// lazımdır — o zaman heç kim login edə bilmir, ona görə bərpa da bu pre-auth ekrandadır.
/// Səlahiyyət fayl + bərpa şifrəsidir. Bərpa ÖZÜ həmişə icazəlidir: yalnız hədəf bazaya yazır,
/// cari sistemə toxunmur («nüsxəm açılırmı?» sınağı). Proqramı bərpa olunmuş bazaya KEÇİRMƏK isə
/// DSN dəyişməsidir və yuxarıdakı qapıya tabedir (<see cref="IsSetupAllowed"/>).
/// </para>
/// </summary>
public partial class RecoveryViewModel : ObservableObject
{
    private readonly ISupabaseService _supabase;
    private readonly IConfigManager _config;
    private readonly IOnboardingConfigService _onboarding;
    private readonly INavigationService _nav;
    private readonly ILogger<RecoveryViewModel> _log;
    private readonly IBackupRestore _restore;

    [ObservableProperty] private string? _configPath;
    [ObservableProperty] private bool _configExists;
    [ObservableProperty] private string? _postgresHostHint;
    [ObservableProperty] private string? _healthCheckMessage;
    [ObservableProperty] private bool _isBusy;

    // ─── Bölmə 3: bağlantı quraşdırması ───

    /// <summary>
    /// Operatorun daxil etdiyi DSN. <b>Heç vaxt loglanmır</b> və ekranda maskalanmır —
    /// istifadəçi onu yazır, deməli onsuz da görür; maskalamaq yazı səhvini tapılmaz edərdi.
    /// </summary>
    [ObservableProperty] private string _dsnInput = string.Empty;

    /// <summary>Şirkət kimliyi (opsional). Boş qalsa First-Run sihirbazı onu yaradır.</summary>
    [ObservableProperty] private string _tenantIdInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchToRestored), nameof(ShowsSwitchLockedHint))]
    private bool _isSetupAllowed;
    [ObservableProperty] private string? _setupLockReason;
    [ObservableProperty] private string? _probeMessage;

    /// <summary>
    /// Yoxlama uğurlu olmadan yazmaq OLMAZ. Bu, «fayl uğurla yazıldı, proqram isə yenə
    /// açılmır» dövrəsini kəsir — səhv DSN artıq diskə düşmür.
    /// </summary>
    [ObservableProperty] private bool _probeSucceeded;

    /// <summary>Sxem yoxdursa yazı yenə mümkündür, lakin istifadəçi miqrasiyalardan xəbərdar edilir.</summary>
    [ObservableProperty] private bool _schemaMissing;

    public ObservableCollection<string> DiagnosticLines { get; } = new();

    // ─── Bölmə 4: nüsxədən bərpa ───

    [ObservableProperty] private string _restoreFilePath = string.Empty;

    /// <summary>Boş hədəf bazanın DSN-i. Heç vaxt loglanmır; uğurlu keçiddən sonra silinir.</summary>
    [ObservableProperty] private string _restoreTargetDsn = string.Empty;

    [ObservableProperty] private string? _restoreStatus;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreFromBackupCommand))]
    private bool _isRestoring;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchToRestored), nameof(ShowsSwitchLockedHint))]
    private BackupRestoreResult? _restoreResult;

    public ObservableCollection<string> RestoreNotes { get; } = new();

    /// <summary>Uğurlu bərpanın hədəfi — «Bu bazaya keç» məhz ona yazır (sahə sonradan dəyişsə belə).</summary>
    private string? _restoredDsn;

    /// <summary>Bərpa olunmuş bazaya keçid: bərpa uğurlu olub VƏ sistem sınıqdır (DSN qapısı).</summary>
    public bool CanSwitchToRestored => RestoreResult is not null && IsSetupAllowed;

    /// <summary>Bərpa olub, lakin sistem sağlamdır — keçidin niyə bağlı olduğunu demək lazımdır.</summary>
    public bool ShowsSwitchLockedHint => RestoreResult is not null && !IsSetupAllowed;

    /// <summary>Nüsxə faylının seçimi; ləğv — <c>null</c>.</summary>
    internal Func<string?> PickBackupFile { get; set; } = DefaultPickBackupFile;

    /// <summary>Bərpa şifrəsi (tək sahə); ləğv — <c>null</c>.</summary>
    internal Func<string, string, string?> AskRecoveryPassword { get; set; } = SecretInputWindow.PromptExistingRecoveryPassword;

    /// <summary>Bəli/Xeyr təsdiqi.</summary>
    internal Func<string, string, bool> Confirm { get; set; } = DefaultConfirm;

    public RecoveryViewModel(
        ISupabaseService supabase,
        IConfigManager config,
        IOnboardingConfigService onboarding,
        INavigationService nav,
        ILogger<RecoveryViewModel> log,
        IBackupRestore restore)
    {
        _supabase = supabase;
        _config = config;
        _onboarding = onboarding;
        _nav = nav;
        _log = log;
        _restore = restore;
        ConfigPath = _config.ConfigFilePath;
        ConfigExists = _config.Exists;
    }

    /// <summary>
    /// Ekran açılanda çağırılır: panelin açıq olub-olmayacağını MÖVCUD vəziyyətə görə
    /// müəyyən edir. View bunu <c>Loaded</c>-də çağırır — konstruktor async iş görə bilməz.
    /// </summary>
    [RelayCommand]
    private async Task InitializeAsync()
    {
        try
        {
            ConfigExists = _config.Exists;

            if (!ConfigExists)
            {
                Allow("Konfiqurasiya faylı yoxdur — bağlantı burada qurulur.");
                return;
            }

            KompasConfig? cfg = null;
            try { cfg = await _config.LoadAsync().ConfigureAwait(true); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "RECOVERY_CONFIG_UNREADABLE");
                Allow("Konfiqurasiya faylı oxunmur (zədəli və ya köhnə format) — yenidən yazıla bilər.");
                return;
            }

            if (string.IsNullOrWhiteSpace(cfg?.PostgresDsn))
            {
                Allow("Config-də Postgres DSN-i yoxdur.");
                return;
            }

            PostgresHostHint = HostHintOf(cfg!.PostgresDsn!);

            if (cfg.TenantId is null)
            {
                Allow("Şirkət kimliyi (TenantId) təyin edilməyib — bu config ilə heç kim login edə bilməz.");
                return;
            }

            // Sağlamlıq yoxlaması: bağlantı işləyirsə sistem sınıq DEYİL və panel bağlanır.
            var health = await _supabase.HealthCheckAsync().ConfigureAwait(true);
            if (health.IsHealthy)
            {
                IsSetupAllowed = false;
                SetupLockReason =
                    "Bağlantı işləyir — bu panel yalnız sistem qoşula bilmədikdə açılır. " +
                    "Bazanı dəyişmək üçün daxil olun və «DB Keçidi» ekranını işlədin.";
                Report("Bağlantı sağlamdır — quraşdırma paneli bağlıdır.");
                return;
            }

            Allow($"Bağlantı alınmır: {health.DiagnosticMessage}");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_INIT_FAILED");
            Allow("Vəziyyət müəyyən edilə bilmədi — panel ehtiyat olaraq açıqdır.");
        }
    }

    /// <summary>DSN-i YOXLAYIR — yazmır.</summary>
    [RelayCommand]
    private async Task ProbeAsync()
    {
        try
        {
            IsBusy = true;
            ProbeSucceeded = false;
            SchemaMissing = false;
            ProbeMessage = "Yoxlanılır…";

            var r = await _onboarding.ProbeAsync(DsnInput).ConfigureAwait(true);

            ProbeSucceeded = r.CanConnect;
            SchemaMissing = r.CanConnect && !r.SchemaReady;
            ProbeMessage = (r.CanConnect ? "✓ " : "✗ ") + r.MessageAz;

            Report(ProbeMessage);
            foreach (var d in r.Details) DiagnosticLines.Add($"    {d}");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_PROBE_FAILED");
            ProbeMessage = "Yoxlama zamanı gözlənilməz xəta — log-a baxın.";
            Report(ProbeMessage);
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Config-i yazır. <see cref="ProbeSucceeded"/> olmadan çağırılmır — düymə də,
    /// bu yoxlama da eyni qaydanı tətbiq edir (View-a etibar edilmir).
    /// </summary>
    [RelayCommand]
    private async Task SaveConnectionAsync()
    {
        if (!IsSetupAllowed)
        {
            Report("Quraşdırma paneli bağlıdır — dəyişiklik yazılmadı.");
            return;
        }

        if (!ProbeSucceeded)
        {
            Report("Əvvəlcə «Yoxla» düyməsini basın — yoxlanılmamış DSN yazılmır.");
            return;
        }

        Guid? tenantId = null;
        if (!string.IsNullOrWhiteSpace(TenantIdInput))
        {
            if (!Guid.TryParse(TenantIdInput.Trim(), out var parsed) || parsed == Guid.Empty)
            {
                Report("Şirkət kimliyi UUID formatında deyil. Boş buraxsanız sihirbaz onu yaradacaq.");
                return;
            }
            tenantId = parsed;
        }

        try
        {
            IsBusy = true;
            var r = await _onboarding.ApplyAsync(
                new OnboardingRequest(PostgresDsn: DsnInput.Trim(), TenantId: tenantId)).ConfigureAwait(true);

            // Nişan BÜTÖV nəticəyə görədir, təkcə `Saved`-ə görə DEYİL: config yazılıb,
            // lakin sxem qurulmayıbsa əməliyyat YARIMÇIQDIR və ✓ yalan olardı — operator
            // «hazırdır» sanıb proqramı istifadəyə verərdi.
            var fullSuccess = r.Saved && r.SchemaError is null;
            Report((fullSuccess ? "✓ " : "✗ ") + r.MessageAz);
            foreach (var d in r.Details) DiagnosticLines.Add($"    {d}");

            if (!r.Saved) return;

            if (r.SchemaError is not null)
            {
                // Config YAZILIB, ona görə aşağıdakı təmizləmə/növbəti-addım axını davam edir,
                // LAKİN səbəb ayrıca, göz qabağında təkrarlanır: `Details` uzun siyahıdır və
                // əsl maneə orada itə bilər.
                Report("SXEM QURULMADI — yuxarıdakı səbəbi həll edib DSN-i yenidən tətbiq edin. "
                       + "Bu vəziyyətdə proqram açılır, lakin cədvəllər natamam olduğu üçün "
                       + "giriş və əməliyyatlar sınacaq.");
            }

            ConfigExists = _config.Exists;
            DsnInput = string.Empty;   // sirr ekranda qalmasın

            // Yazı uğurlu oldusa panelin açıq qalmasına ehtiyac yoxdur; növbəti addımı
            // AÇIQ göstəririk, əks halda istifadəçi «indi nə edim?» sualı ilə qalır.
            if (r.TenantIdMissing)
            {
                Report("Növbəti addım: İlk-Quraşdırma sihirbazı — şirkət, mağaza və CEO orada yaradılır.");
                NavigateSafely("onboarding");
            }
            else
            {
                Report("Növbəti addım: Login ekranından daxil olun.");
                NavigateSafely("login");
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_SAVE_FAILED");
            Report("Yazma zamanı gözlənilməz xəta — log-a baxın.");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Quraşdırma paketi faylının seçimi; ləğv — <c>null</c>.</summary>
    internal Func<string?> PickInstallBundle { get; set; } = DefaultPickInstallBundle;

    /// <summary>Paketin kodu (görünən mətn — 20 simvolu gizli sahədə yazmaq səhvə açıqdır); ləğv — <c>null</c>.</summary>
    internal Func<string?> AskBundleCode { get; set; } = () => Views.Shared.ReasonInputWindow.Prompt(
        "Quraşdırma paketinin kodu",
        "Paketi yaradan kompüterdə göstərilən 20 simvollu kod (tirelər vacib deyil).",
        minLength: 20, hint: "XXXX-XXXX-XXXX-XXXX-XXXX", multiline: false);

    /// <summary>
    /// QURAŞDIRMA PAKETİNDƏN — ikinci kompüteri birinci ilə EYNİ açarlarla qurur: bağlantı, şirkət,
    /// parol/PIN pepper-i və sirr açarı paketdən gəlir (2026-09-28). Bu, DSN yazmaqdır, ona görə
    /// «Bağlantı quraşdırması» ilə EYNİ qapıya tabedir: yalnız sistem qoşula bilmədikdə.
    /// </summary>
    [RelayCommand]
    private async Task InstallFromBundleAsync()
    {
        if (!IsSetupAllowed)
        {
            Report("Quraşdırma paneli bağlıdır — paket tətbiq olunmadı.");
            return;
        }

        var path = PickInstallBundle();
        if (string.IsNullOrWhiteSpace(path)) return;
        var code = AskBundleCode();
        if (string.IsNullOrWhiteSpace(code)) return;

        try
        {
            IsBusy = true;
            var r = await _onboarding.ApplyInstallBundleAsync(
                await File.ReadAllBytesAsync(path).ConfigureAwait(true), code).ConfigureAwait(true);
            var fullSuccess = r.Saved && r.SchemaError is null;
            Report((fullSuccess ? "✓ " : "✗ ") + r.MessageAz);
            foreach (var d in r.Details) DiagnosticLines.Add($"    {d}");
            if (!r.Saved) return;

            ConfigExists = _config.Exists;
            Report("Növbəti addım: Login ekranından daxil olun — parollar digər kompüterdəki kimidir.");
            NavigateSafely("login");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_BUNDLE_FAILED");
            Report(UserFacingError.Describe(ex, "Paket tətbiq olunmadı"));
        }
        finally { IsBusy = false; }
    }

    private static string? DefaultPickInstallBundle()
    {
        var ext = KompasOS.Infrastructure.Security.InstallBundle.FileExtension;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Quraşdırma paketini seçin",
            Filter = $"KompasOS quraşdırma paketi (*{ext})|*{ext}|Bütün fayllar|*.*",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    [RelayCommand]
    private void BrowseBackupFile()
    {
        try
        {
            var path = PickBackupFile();
            if (!string.IsNullOrWhiteSpace(path)) RestoreFilePath = path;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_PICK_BACKUP_FAILED");
            RestoreStatus = "Fayl seçimi açılmadı — yolu əl ilə yazın.";
        }
    }

    private bool CanRestore() => !IsRestoring;

    /// <summary>
    /// Nüsxəni boş bazaya bərpa edir. Cari config-ə və cari bazaya TOXUNMUR — keçid ayrıca addımdır.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreFromBackupAsync()
    {
        var file = RestoreFilePath.Trim().Trim('"');
        var dsn = RestoreTargetDsn.Trim();
        if (!File.Exists(file)) { RestoreStatus = "✗ Nüsxə faylı tapılmadı — «Fayl seç» ilə seçin."; return; }
        if (dsn.Length == 0) { RestoreStatus = "✗ Boş hədəf bazanın bağlantı sətrini yazın."; return; }

        var password = AskRecoveryPassword(
            "Bərpa şifrəsi",
            "Nüsxəni alan şirkətin bərpa şifrəsi. Nüsxə YENİ, boş bazaya yüklənəcək — cari baza toxunulmur.");
        if (string.IsNullOrEmpty(password)) return;

        IsRestoring = true;
        RestoreResult = null;
        _restoredDsn = null;
        RestoreNotes.Clear();
        // Progress<T> UI kontekstini tutur — mühərrik thread pool-dan yazsa da mətn UI-da yenilənir.
        // Mesaj isə POST olunur, yəni yekun statusdan SONRA çatıb onu köhnə «Yüklənir…» ilə əvəz edə
        // bilər (kontekst olmayanda — thread pool-da — bu, həqiqətən baş verdi). Bağlanmış qapı
        // gecikmiş mesajı atır; kilid yoxlama ilə yazmanı bir addım edir.
        var progressGate = new object();
        var finished = false;
        var progress = new Progress<string>(message =>
        {
            lock (progressGate) { if (!finished) RestoreStatus = message; }
        });
        try
        {
            BackupRestoreResult result;
            try { result = await _restore.RestoreAsync(file, password, dsn, progress).ConfigureAwait(true); }
            finally { lock (progressGate) finished = true; }
            _restoredDsn = dsn;
            RestoreResult = result;
            RestoreStatus =
                $"✓ Bərpa tamamlandı: {result.TableCount} cədvəl, {result.RowCount} sətir — " +
                $"nüsxə anı {result.SnapshotAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}.";
            foreach (var note in result.Notes) RestoreNotes.Add(note);
            Report($"Nüsxədən bərpa tamamlandı ({result.TableCount} cədvəl, {result.RowCount} sətir).");
        }
        catch (BackupWrongPasswordException)
        {
            RestoreStatus = "✗ Bərpa şifrəsi bu nüsxəni açmır.";
        }
        catch (BackupException ex)
        {
            RestoreStatus = "✗ " + ex.Message;
            _log.LogWarning("RECOVERY_RESTORE_REFUSED {Reason}", ex.Message);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_RESTORE_FAILED");
            RestoreStatus = "✗ Bərpa gözlənilmədən dayandı — log-a baxın. Hədəf bazada heç nə qalmır (tək tranzaksiya).";
        }
        finally { IsRestoring = false; }
    }

    /// <summary>
    /// Proqramı bərpa olunmuş bazaya keçirir: DSN, şirkət və nüsxədəki pepper config-ə yazılır.
    /// DSN dəyişməsi olduğu üçün <see cref="IsSetupAllowed"/> qapısına tabedir.
    /// </summary>
    [RelayCommand]
    private async Task SwitchToRestoredAsync()
    {
        if (RestoreResult is not { } result || _restoredDsn is null) return;
        if (!IsSetupAllowed)
        {
            Report("Sistem hazırda işləyən bazaya bağlıdır — keçid bu ekrandan edilmir.");
            return;
        }
        if (!Confirm("Bu bazaya keç",
                "Proqram bərpa olunmuş bazaya keçiriləcək. Bu kompüterin bağlantısı, şirkəti və parol " +
                "pepper-i nüsxədəkinə yazılacaq. Davam edilsin?"))
            return;

        try
        {
            IsBusy = true;
            var r = await _onboarding.ApplyAsync(new OnboardingRequest(
                PostgresDsn: _restoredDsn, TenantId: result.TenantId, RestoredPepper: result.Pepper, SecretKey: result.SecretKey)).ConfigureAwait(true);
            var fullSuccess = r.Saved && r.SchemaError is null;
            Report((fullSuccess ? "✓ " : "✗ ") + r.MessageAz);
            foreach (var d in r.Details) DiagnosticLines.Add($"    {d}");
            if (!r.Saved) return;

            ConfigExists = _config.Exists;
            _restoredDsn = null;
            RestoreTargetDsn = string.Empty;   // sirr ekranda qalmasın
            Report("Növbəti addım: Login ekranından bərpa olunmuş şirkətin hesabı ilə daxil olun.");
            NavigateSafely("login");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_SWITCH_FAILED");
            Report("Keçid zamanı gözlənilməz xəta — log-a baxın.");
        }
        finally { IsBusy = false; }
    }

    private static string? DefaultPickBackupFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Ehtiyat nüsxə faylını seçin",
            Filter = "KompasOS ehtiyat nüsxəsi (*.kbak)|*.kbak",
            CheckFileExists = true,
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private static bool DefaultConfirm(string title, string message) =>
        KompasDialog.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    /// <summary>Login ekranına qayıt — Recovery-yə tək istiqamətli girib qalmasın deyə (bug fix).</summary>
    [RelayCommand]
    private void BackToLogin() => NavigateSafely("login");

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        try
        {
            IsBusy = true;
            HealthCheckMessage = "Bağlantı sınanılır…";
            var r = await _supabase.HealthCheckAsync();
            HealthCheckMessage = r.IsHealthy
                ? $"✓ Bağlantı canlıdır. {r.DiagnosticMessage}"
                : $"✗ {r.DiagnosticMessage}";
            DiagnosticLines.Add($"[{DateTime.Now:HH:mm:ss}] {HealthCheckMessage}");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "TestConnection xəta");
            HealthCheckMessage = "Exception — log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", "logs");
        OpenPath(dir, isDirectory: true,
            missingMessage: $"Log qovluğu hələ yoxdur: {dir}\n" +
                            "Tətbiq bu maşında heç vaxt uğurla başlamayıbsa qovluq yaradılmır.");
    }

    [RelayCommand]
    private void OpenConfigFolder()
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            Report("Konfiqurasiya yolu təyin edilməyib — sistem hələ qurulmayıb. " +
                   "Quraşdırma sihirbazını işlədin.");
            return;
        }

        OpenPath(dir, isDirectory: true,
            missingMessage: $"Konfiqurasiya qovluğu hələ yoxdur: {dir}\n" +
                            "Quraşdırma sihirbazı tamamlanmayıbsa fayl və qovluq yaradılmır.");
    }

    [RelayCommand]
    private void OpenSchemaSnapshot()
    {
        var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", "schema-snapshot.json");
        OpenPath(f, isDirectory: false,
            missingMessage: "schema-snapshot.json hələ yaradılmayıb. --dump-schema rejimini işlət.");
    }

    /// <summary>
    /// Y-60 — bərpa ekranının düymələri SƏSSİZ olmamalıdır.
    ///
    /// <para>
    /// <b>Tapılan hal.</b> <c>OpenLogsFolder</c> və <c>OpenConfigFolder</c>
    /// <c>if (Directory.Exists(dir))</c> ilə yazılmışdı və <c>else</c> qolu YOX idi.
    /// Qovluq olmayanda düymə heç nə etmirdi: nə pəncərə açılır, nə mesaj görünür.
    /// Bu ekran məhz o an istifadə olunur ki, sistem artıq işləmir — istifadəçi
    /// «düymə xarabdır» ilə «qovluq yoxdur» arasında fərq qoya bilmir və dəstəyə
    /// verəcək heç bir fakt qalmır.
    /// </para>
    ///
    /// <para>
    /// <c>Process.Start</c> özü də səssiz deyil: shell assosiasiyası yoxdursa və ya
    /// siyasət bloklayırsa <see cref="System.ComponentModel.Win32Exception"/> atır.
    /// Əvvəl bu istisna guard-sız idi və birbaşa <c>DispatcherUnhandledException</c>-a
    /// çıxırdı — yəni bərpa ekranı prosesi ÖLDÜRƏ bilərdi.
    /// </para>
    /// </summary>
    private void OpenPath(string path, bool isDirectory, string missingMessage)
    {
        var exists = isDirectory ? Directory.Exists(path) : File.Exists(path);
        if (!exists)
        {
            Report(missingMessage);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Report($"Açıldı: {path}");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_OPEN_PATH_FAILED {Path}", path);
            Report($"Açıla bilmədi: {path}\nSəbəb: {UserFacingError.Describe(ex)}");
        }
    }

    private void Allow(string reason)
    {
        IsSetupAllowed = true;
        SetupLockReason = null;
        Report(reason);
    }

    private void NavigateSafely(string route)
    {
        try { _nav.NavigateTo(route); }
        catch (Exception ex) { _log.LogError(ex, "Recovery → {Route} naviqasiyası uğursuz.", route); }
    }

    /// <summary>
    /// DSN-dən YALNIZ host hissəsini çıxarır. Parol və istifadəçi adı ekranda göstərilmir —
    /// bu sətir dəstəyə skrinşot kimi göndərilə bilər.
    /// </summary>
    private static string HostHintOf(string dsn)
    {
        try
        {
            if (dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
                || dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(dsn);
                return $"{uri.Host}:{(uri.Port > 0 ? uri.Port : 5432)}";
            }

            foreach (var part in dsn.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2 && kv[0].Trim().Equals("Host", StringComparison.OrdinalIgnoreCase))
                    return kv[1].Trim();
            }
        }
        catch (Exception ex)
        {
            // Format tanınmadı — host ipucu göstərmirik. Bu, diaqnostikadır, kritik yol deyil.
            Trace.WriteLine($"[RecoveryViewModel.HostHint] {ex.GetType().Name}");
        }

        return "(naməlum)";
    }

    /// <summary>
    /// Nəticəni HƏM status sətrinə, HƏM diaqnostika jurnalına yazır. Jurnal sətri
    /// TƏK SƏTİRDİR — orada `TextWrapping` yoxdur və çoxsətirli mətn siyahını dağıdır.
    /// </summary>
    private void Report(string message)
    {
        HealthCheckMessage = message;
        var oneLine = message.Replace("\r\n", " · ").Replace("\n", " · ");
        DiagnosticLines.Add($"[{DateTime.Now:HH:mm:ss}] {oneLine}");
    }
}
