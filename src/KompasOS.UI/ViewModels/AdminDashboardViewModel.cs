using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Controls.HaulixShell;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Login-dən sonrakı İLK ekran.
/// <para>
/// <b>Yükləmə heç vaxt istisna sızdırmır (K-12).</b> Əvvəl <c>LoadAsync</c> guard-sız idi və
/// view onu <c>Loaded += async (_,_) => await vm.LoadAsync();</c> ilə çağırırdı — yəni gizli
/// <c>async void</c>. DB əlçatmaz olanda istisna heç kimin tutmadığı yerə çıxır və
/// <c>App.xaml.cs</c>-dəki <c>args.Handled = false</c> ilə PROSESİ ÖLDÜRÜRDÜ: miqrasiyanı
/// doğuran simptomun eynisi. İndi hər bölmə AYRICA guard-lıdır (Python-un
/// <c>SectionResult</c> izolyasiyası) — birinin uğursuzluğu ekranın qalanını boş qoymur.
/// </para>
/// </summary>
public partial class AdminDashboardViewModel : ObservableObject
{
    private readonly ISupabaseService _db;
    private readonly IEmployeeDirectory _dir;
    private readonly ICurrentActorContext _actor;
    private readonly IKioskLauncher _kiosk;
    private readonly ILogger<AdminDashboardViewModel> _log;

    public ObservableCollection<StatCard> Stats { get; } = new();

    [ObservableProperty] private string? _dbHealthMessage;

    /// <summary>DB nişanı REAL vəziyyəti göstərir — əvvəl XAML-də sabit «Online» yazılırdı.</summary>
    [ObservableProperty] private StatusKind _dbHealthKind = StatusKind.Gözləmə;
    [ObservableProperty] private string _dbHealthLabel = "Yoxlanılır";

    /// <summary>Ekran səviyyəli xəta mətni — istifadəçi üçün görünən, yalnız log deyil.</summary>
    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty] private bool _isBusy;

    /// <summary>
    /// Kiosk-ı başlatmaq üçün icazə: Store Manager və yuxarısı (mağaza terminalını
    /// aktivləşdirmək store meneceri qərarıdır). Python `start_kiosk` icazə check-i.
    /// </summary>
    public bool CanStartKiosk => _actor.IsAuthenticated
        && (_actor.ActorRole == SystemRole.Root
         || _actor.ActorRole == SystemRole.Ceo
         || _actor.ActorRole == SystemRole.Admin
         || _actor.ActorRole == SystemRole.HrAdmin
         || _actor.ActorRole == SystemRole.StoreManager);

    /// <summary>
    /// «Root Control» sürətli-keçid düyməsinin görünmə qapısı.
    ///
    /// <para>
    /// <b>Y-52 düzəlişi.</b> Düymə əvvəl HEÇ BİR qapı olmadan render olunurdu, marşrut isə
    /// <c>RouteAccessPolicy.RootOnly()</c>-dir. Nəticədə Admin, HR və CEO düyməni görür,
    /// klikləyir və izahsız rədd alırdı — «görmək = səlahiyyət» qaydasının birbaşa
    /// pozuntusu (CLAUDE.md). Yanındakı Kiosk düyməsində naxış onsuz da vardı, bu düymədə
    /// tətbiq edilməmişdi.
    /// </para>
    ///
    /// <para>
    /// Şərt marşrutun qapısı ilə EYNİ olmalıdır — biri dəyişsə digəri də dəyişməlidir,
    /// əks halda «görünür, amma açılmır» hal geri qayıdar.
    /// </para>
    /// </summary>
    public bool CanOpenRootControl =>
        _actor.IsAuthenticated && _actor.ActorRole == SystemRole.Root;

    public AdminDashboardViewModel(
        ISupabaseService db,
        IEmployeeDirectory dir,
        ICurrentActorContext actor,
        IKioskLauncher kiosk,
        ILogger<AdminDashboardViewModel>? log = null)
    {
        _db = db;
        _dir = dir;
        _actor = actor;
        _kiosk = kiosk;
        _log = log ?? NullLogger<AdminDashboardViewModel>.Instance;
        RebuildStaticStats();
        // Auth dəyişəndə CanStartKiosk INotifyPropertyChanged fire — düymə görünür/gizli.
        _actor.AuthChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanStartKiosk));
            OnPropertyChanged(nameof(CanOpenRootControl));
        };
    }

    [RelayCommand]
    private void StartKiosk() => _kiosk.StartKiosk();

    /// <summary>
    /// Mənbəsiz (yalnız katalogdan hesablanan) kartlar. HƏMİŞƏ <c>Clear()</c> ilə başlayır:
    /// WPF <c>Loaded</c> hər re-attach-də işləyir və əvvəllər kartlar üst-üstə yığılıb
    /// EKRANDA DUBLİKAT olurdu (K-12/UI#19).
    /// </summary>
    private void RebuildStaticStats()
    {
        Stats.Clear();
        Stats.Add(new StatCard("Permission flag-ları", PermissionCatalog.All.Count.ToString(), "ShieldOutline"));
        Stats.Add(new StatCard("ROOT_ONLY", PermissionCatalog.RootOnlyPermissions.Count.ToString(), "Lock"));
        Stats.Add(new StatCard("Camera-only", PermissionCatalog.CameraOnlyPermissions.Count.ToString(), "Camera"));
        Stats.Add(new StatCard("Rol sayı", Enum.GetValues<SystemRole>().Length.ToString(), "AccountGroup"));
    }

    /// <summary>
    /// Ekranı yükləyir. <b>İstisna ATMIR</b> — çağıran view onu «atəşlə-unut» edir.
    /// İki bölmə (DB sağlamlığı, aktiv işçi sayı) bir-birindən ASILI DEYİL: biri düşəndə
    /// digəri göstərilir və səbəb ekranda görünür.
    /// </summary>
    public async Task LoadAsync()
    {
        IsBusy = true;
        StatusMessage = string.Empty;
        RebuildStaticStats();
        try
        {
            var failures = 0;
            failures += await LoadDbHealthAsync() ? 0 : 1;
            failures += await LoadEmployeeCountAsync() ? 0 : 1;

            if (failures > 0)
                StatusMessage = "Panel qismən yükləndi — aşağıdakı bölmələrdə xəta var. " +
                                "Şəbəkə/DB bağlantısını yoxlayın.";
        }
        catch (Exception ex)
        {
            // Bölmə guard-larından kənar gözlənilməz hal (məs. scope qurulması).
            _log.LogError(ex, "ADMIN_DASHBOARD_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Panel yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    private async Task<bool> LoadDbHealthAsync()
    {
        try
        {
            // ConfigureAwait(true) — davamı UI thread-də qalır (ObservableCollection update-i)
            var h = await _db.HealthCheckAsync();
            DbHealthMessage = h.IsHealthy ? $"✓ DB canlıdır — {h.DiagnosticMessage}" : $"✗ {h.DiagnosticMessage}";
            DbHealthKind = h.IsHealthy ? StatusKind.Aktiv : StatusKind.Problem;
            DbHealthLabel = h.IsHealthy ? "Online" : "Offline";
            return h.IsHealthy;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ADMIN_DASHBOARD_DB_HEALTH_FAILED");
            DbHealthMessage = UserFacingError.Describe(ex, "✗ DB yoxlanışı alınmadı");
            DbHealthKind = StatusKind.Problem;
            DbHealthLabel = "Offline";
            return false;
        }
    }

    private async Task<bool> LoadEmployeeCountAsync()
    {
        try
        {
            var emps = await _dir.ListActiveAsync(_actor.CurrentScope);
            Stats.Add(new StatCard("Aktiv işçilər", emps.Count.ToString(), "AccountCheck"));
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ADMIN_DASHBOARD_EMPLOYEE_COUNT_FAILED");
            // Kart GİZLƏDİLMİR: «məlumat yoxdur» ilə «sıfır işçi» fərqli şeylərdir.
            Stats.Add(new StatCard("Aktiv işçilər", "—", "AccountCheck"));
            return false;
        }
    }
}

public sealed record StatCard(string TitleAz, string Value, string IconKind);
