using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.UseCases;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.Views.Positions;

/// <summary>
/// SPEC bölmə 3 / Faza 2.4 — Discord-tərzi flag matrisi. Kateqoriyalar üzrə
/// tab-larda bölünüb; hardlock/kamera-only qatı ikonlarla göstərilir, redaktə
/// bacarığı isə <see cref="PermissionGuard"/>-ın strukturuna hörmət edir —
/// UI struktur qadağalarını yumşaltmır, sadəcə görüntüyə çevirir.
/// </summary>
public partial class FlagGridWindow : Window
{
    private readonly PositionManagementUseCase _useCase;
    private readonly Guid _tenantId;
    private readonly Guid _positionId;
    private readonly Employee _actor;
    private readonly Position _actorPosition;
    private readonly HashSet<Permission> _initial;

    /// <summary>Y-17 — yadda saxlama təkrar-giriş qapısı (yalnız UI thread-dən oxunur/yazılır).</summary>
    private bool _saving;

    public ObservableCollection<FlagCategory> Categories { get; } = new();

    public bool ChangesApplied { get; private set; }

    private FlagGridWindow(
        PositionManagementUseCase useCase,
        Guid tenantId,
        Position target,
        Employee actor,
        Position actorPosition)
    {
        InitializeComponent();
        _useCase = useCase;
        _tenantId = tenantId;
        _positionId = target.Id;
        _actor = actor;
        _actorPosition = actorPosition;
        _initial = new HashSet<Permission>(target.GrantedFlags);

        TitleText.Text = $"«{target.NameAz}» — flag matrisi";
        // Sistem rolunda yalnız kataloqun bağlı siyahısı açıqdır (`Position.AllowsFlagChange` — use-case
        // eyni metodu yoxlayır). Heç bir xana dəyişdirilə bilmirsə «Yadda saxla» mənasızdır.
        var anyEditable = PermissionCatalog.All.Any(d => target.AllowsFlagChange(d.Permission));
        SaveButton.IsEnabled = anyEditable;
        StatusText.Text = !target.IsSystem
            ? "Toggle-ları dəyişib «Yadda saxla» ilə tətbiq edin. Struktur qadağalar (kilid ikonları) UI-də açıla bilməz."
            : anyEditable
                ? $"Sistem rolu: yalnız bunlar dəyişdirilə bilər — {PermissionCatalog.AdjustableOnSystemRolesNames()}. "
                  + "Dəyişiklik bu roldakı işçilərə növbəti girişdə tətbiq olunur."
                : "Ortaq sistem şablonu: dəyişiklik yalnız şirkətin öz vəzifə nüsxəsində mümkündür.";

        BuildCategories(target);
        DataContext = this;
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }

    /// <summary>Modal göstərir; heç bir dəyişiklik tətbiq olunmasa <c>false</c> qaytarır.</summary>
    public static bool ShowFor(
        PositionManagementUseCase useCase,
        Guid tenantId,
        Position target,
        Employee actor,
        Position actorPosition)
    {
        var win = new FlagGridWindow(useCase, tenantId, target, actor, actorPosition);
        win.ShowDialog();
        return win.ChangesApplied;
    }

    private void BuildCategories(Position target)
    {
        var actorRole = _actorPosition.EffectiveSystemRole;
        var isRootActor = actorRole == SystemRole.Root;
        var isCeoActor = actorRole == SystemRole.Ceo;
        var isCameraTypeTarget = target.IsCameraType;
        var isStoreTierTarget = target.IsStoreTier
            || target.EffectiveSystemRole == SystemRole.StoreManager
            || target.EffectiveSystemRole == SystemRole.Seller;

        var groups = new (string Az, string[] Match)[]
        {
            // Birinci qrupdur: «sales_points» əks halda «Cərimə» qrupuna düşürdü, hədiyyə flag-ləri
            // isə heç bir açar sözə uyğun gəlmədiyi üçün «System»-ə — Root onları axtarıb tapmazdı.
            ("Xal & Hədiyyə", new[] { "sales_points", "reward" }),
            ("İşçi", new[] { "employee", "leave", "shift", "task", "attendance", "position",
                              "role", "performance", "transfer", "review", "attrition",
                              "pin", "password", "session", "incident", "documents" }),
            ("Cərimə", new[] { "fine", "pos_thresholds", "return", "verify_returns",
                                "override_return", "dual_control", "publish_fines",
                                "campaign" }),
            ("ERP", new[] { "erp", "sync_conflicts", "drive", "sales_review", "correction",
                             "catalog", "webhook", "telegram", "workmodes", "work_modes" }),
            ("System", new[] { "backup", "plugin", "license", "permissions", "system_limits",
                                "switch_db", "devices", "audit", "dashboard", "digest",
                                "widget", "break_glass", "whats_new", "revoke_sessions",
                                "operator_performance", "system_health", "technical_support",
                                "exception", "internal_request", "bulk", "campaigns",
                                "face_exempt", "broadcast", "store_audit", "reports",
                                "contact_support" })
        };

        foreach (var (az, _) in groups)
            Categories.Add(new FlagCategory(az));

        foreach (var desc in PermissionCatalog.All.OrderBy(d => d.DbKey))
        {
            var categoryIdx = ChooseCategory(desc.DbKey, groups);
            var isGranted = _initial.Contains(desc.Permission);

            // Editability qərarı: sistem rolu → söhbət flag-lərindən başqa oxu-yönlü;
            // hardlock RootOnly → yalnız Root aça bilər;
            // hardlock RootCeo → Root/Ceo aça bilər;
            // camera-only + store-tier hədəf → strukturi qadağa.
            string? disabledReason = null;
            var editable = target.AllowsFlagChange(desc.Permission);
            if (!editable)
                disabledReason = target.TenantId is null
                    ? "Ortaq sistem şablonu — dəyişdirilmir."
                    : "Sistem rolunun tərifi — dəyişdirilmir. Lazımdırsa yeni rol yaradın və ya fərdi icazə verin.";

            if (editable && desc.Hardlock == HardlockLevel.RootOnly && !isRootActor)
            {
                editable = false;
                disabledReason = "ROOT_ONLY hardlock — yalnız Root aça bilər.";
            }
            if (editable && desc.Hardlock == HardlockLevel.RootCeo && !(isRootActor || isCeoActor))
            {
                editable = false;
                disabledReason = "ROOT/CEO hardlock — Admin və aşağı aça bilməz.";
            }
            // K-05: qapı üç AYRI qaydadan ibarətdir (domendəki `PermissionGuard.CanGrant` ilə
            // eyni sıra). Əvvəl hər iki şərt `IsCameraOnly`-yə baxırdı və `ExcludesCameraRole`
            // qaydası UI-da ÜMUMİYYƏTLƏ yox idi — nəticədə grid kamera operatoru üçün
            // `can_publish_fines` xanasını REDAKTƏ EDİLƏ BİLƏN göstərirdi.
            if (editable && desc.IsAntiFraud && isStoreTierTarget)
            {
                editable = false;
                disabledReason = "Struktur qadağa (anti-fraud) — mağaza-pilləli rolda bu flag ola bilməz.";
            }
            if (editable && desc.ExcludesCameraRole && isCameraTypeTarget)
            {
                editable = false;
                disabledReason = "Struktur qadağa (SEC-001) — cəriməni YARADAN onu TƏSDİQ edə bilməz.";
            }
            if (editable && desc.IsCameraOnly && !isCameraTypeTarget)
            {
                editable = false;
                disabledReason = "Struktur qadağa (anti-fraud) — bu flag yalnız kamera-tipli rolda.";
            }
            if (editable && desc.Permission == Permission.CanApproveDualControlOverride && isCameraTypeTarget)
            {
                editable = false;
                disabledReason = "Struktur qadağa (SEC-001) — operator öz override-ını özü təsdiqləyə bilməz.";
            }

            Categories[categoryIdx].Flags.Add(new FlagRow(desc, isGranted, editable, disabledReason));
        }

        foreach (var cat in Categories) cat.RefreshCounts();
    }

    private static int ChooseCategory(string dbKey, (string Az, string[] Match)[] groups)
    {
        for (int i = 0; i < groups.Length; i++)
            foreach (var m in groups[i].Match)
                if (dbKey.Contains(m, StringComparison.OrdinalIgnoreCase)) return i;
        // Defolt System kateqoriyası.
        return groups.Length - 1;
    }

    /// <summary>
    /// Y-17 — <b>hadisə handler-i tam guard-lıdır.</b>
    ///
    /// <para>
    /// Əvvəl bu metod <c>async void</c> idi və YALNIZ <c>try/finally</c> daşıyırdı: daxili
    /// <c>catch</c> ancaq <c>GrantFlagAsync</c>/<c>RevokeFlagAsync</c> çağırışlarını əhatə
    /// edirdi. <c>DialogResult</c> setter-i (pəncərə <c>ShowDialog</c> ilə açılmayıbsa
    /// <see cref="InvalidOperationException"/> atır) və <c>MessageBox.Show</c> həmin
    /// müdafiədən KƏNARDA qalırdı. <c>async void</c>-dən sızan istisna isə birbaşa
    /// <c>DispatcherUnhandledException</c>-a çıxır və prosesi öldürür — operatorun yadda
    /// saxlamamış icazə dəyişiklikləri itir. İcazə matrisi məhz yadda saxlama anında
    /// çökməməli olan ekrandır.
    /// </para>
    ///
    /// <para>
    /// İndi <c>async void</c> yalnız NAZİK qabıqdır: bütün iş <see cref="SaveAsync"/>-dədir
    /// və heç bir yol istisna sızdırmır.
    /// </para>
    /// </summary>
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await SaveAsync();
        }
        catch (Exception ex)
        {
            // Bura normalda ÇATILMIR — `SaveAsync` özü tam guard-lıdır. Bu, son sipərdir:
            // burada bir istisna sızsa proses ölərdi.
            System.Diagnostics.Trace.WriteLine($"[FlagGridWindow.Save_Click] {ex}");
            TrySetStatus("Yadda saxlama gözlənilmədən dayandı — dəyişikliklər tətbiq olunmaya bilər.");
        }
    }

    /// <summary>
    /// Yadda saxlamanın ƏSL gövdəsi. Hər addım — flag yazılışı, dialoq nəticəsinin təyini,
    /// xəbərdarlıq pəncərəsi — ayrıca tutulur.
    /// </summary>
    private async Task SaveAsync()
    {
        // Təkrar-giriş qapısı: `IsEnabled = false` UI thread-də sinxron işləyir, lakin
        // pəncərə klaviatura ilə də (Enter) işə salına bilər — bayraq daha etibarlıdır.
        if (_saving) return;
        _saving = true;

        SaveButton.IsEnabled = false;
        StatusText.Text = "Yazılır…";
        try
        {
            int added = 0, removed = 0, failed = 0;
            var errors = new List<string>();
            foreach (var cat in Categories)
                foreach (var row in cat.Flags)
                {
                    var wasGranted = _initial.Contains(row.Permission);
                    if (row.IsGranted == wasGranted) continue;

                    try
                    {
                        if (row.IsGranted)
                        {
                            await _useCase.GrantFlagAsync(
                                _tenantId, _actor, _positionId, row.Permission, _positionId);
                            added++;
                        }
                        else
                        {
                            await _useCase.RevokeFlagAsync(
                                _tenantId, _actor, _positionId, row.Permission);
                            removed++;
                        }
                    }
                    catch (Exception ex)
                    {
                        // PENTEST FIX F-1: ex.Message dialog-a birbaşa yazılırdı — permission
                        // yazan operator DB/stack izini görməməlidir. İndi yalnız flag adı və
                        // ümumi "uğursuz" göstərilir; texniki detal Trace-də.
                        System.Diagnostics.Trace.WriteLine($"[FlagGridWindow.Save {row.DbKey}] {ex}");
                        failed++;
                        errors.Add($"{row.DbKey}: dəyişiklik tətbiq olunmadı");
                        row.IsGranted = wasGranted;
                    }
                }

            ChangesApplied = added + removed > 0;
            StatusText.Text = $"Tətbiq olundu: +{added} / −{removed}. Uğursuz: {failed}.";
            if (failed == 0)
            {
                TryCloseWithResult(ChangesApplied);
                return;
            }
            try
            {
                KompasDialog.Show(string.Join(Environment.NewLine, errors),
                    "Bəzi dəyişikliklər uğursuz oldu",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                // Dialoq göstərilə bilmədi (məsələn shutdown gedir) — nəticə onsuz da
                // `StatusText`-dədir; bunun üçün prosesi öldürmək olmaz.
                System.Diagnostics.Trace.WriteLine($"[FlagGridWindow.Save errors dialog] {ex}");
            }
        }
        finally
        {
            _saving = false;
            SaveButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// <c>DialogResult</c> setter-i pəncərə <c>ShowDialog</c> ilə açılmayıbsa istisna atır.
    /// Y-17: bu, əvvəl guard-sız idi və <c>async void</c> yolu ilə prosesi öldürürdü.
    /// </summary>
    private void TryCloseWithResult(bool result)
    {
        try { DialogResult = result; }
        catch (InvalidOperationException ex)
        {
            System.Diagnostics.Trace.WriteLine($"[FlagGridWindow.DialogResult] {ex}");
            try { Close(); } catch { /* pəncərə artıq bağlanıb */ }
        }
    }

    /// <summary>Pəncərə artıq bağlanıbsa status yazısı da mövcud olmaya bilər.</summary>
    private void TrySetStatus(string text)
    {
        try { StatusText.Text = text; } catch { /* vizual ağac söküldü */ }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => TryCloseWithResult(ChangesApplied);

    /// <summary>
    /// Öz başlıq zolağımızdan sürükləmə — nativ çərçivə olmadığı üçün lazımdır.
    ///
    /// <para>
    /// <c>DragMove</c> düymə buraxılıbsa istisna atır (siçan «tutulmuş» sayılmır),
    /// ona görə hər çağırış qorunur: pəncərəni sürükləmək cəhdi proqramı öldürməməlidir.
    /// </para>
    /// </summary>
    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState != System.Windows.Input.MouseButtonState.Pressed) return;
        try { DragMove(); }
        catch (InvalidOperationException ex)
        {
            System.Diagnostics.Trace.WriteLine($"[FlagGridWindow.DragMove] {ex}");
        }
    }

    /// <summary>
    /// Esc bağlayır. <c>IsCancel="True"</c> QƏSDƏN işlədilmir: o, həm də
    /// <c>DialogResult</c> təyin edir və artıq bağlanmış pəncərədə
    /// <see cref="InvalidOperationException"/> verir — layihədə bu, digər
    /// dialoqlarda bir dəfə baş verib.
    /// </summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e is not null && e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            TryCloseWithResult(ChangesApplied);
            return;
        }

        base.OnPreviewKeyDown(e!);
    }
}

public sealed class FlagCategory
{
    public FlagCategory(string nameAz) { NameAz = nameAz; }
    public string NameAz { get; }
    public ObservableCollection<FlagRow> Flags { get; } = new();
    public string EnabledCountText => $"{Flags.Count(f => f.IsGranted)}/{Flags.Count}";
    public void RefreshCounts() { /* text is computed on-demand; hook only for future data binding */ }
}

public sealed class FlagRow : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isGranted;

    public FlagRow(PermissionDescriptor descriptor, bool isGranted, bool isEditable, string? disabledReason)
    {
        Permission = descriptor.Permission;
        DbKey = descriptor.DbKey;
        DisplayName = descriptor.DescriptionAz;
        Hardlock = descriptor.Hardlock;
        // K-05: nişan artıq «anti-fraud» mənasını daşıyır — grid-də qırmızı işarə
        // ÜÇ qaydanın hər hansı biri tətbiq olunanda görünməlidir, yalnız birində yox.
        IsCameraOnly = descriptor.IsAntiFraud;
        _isGranted = isGranted;
        IsEditable = isEditable;
        DisabledReason = disabledReason;
    }

    public Permission Permission { get; }
    public string DbKey { get; }
    public string DisplayName { get; }
    public HardlockLevel Hardlock { get; }
    public bool IsCameraOnly { get; }
    public bool IsEditable { get; }
    public string? DisabledReason { get; }

    public bool IsGranted
    {
        get => _isGranted;
        set
        {
            if (_isGranted == value) return;
            _isGranted = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsGranted)));
        }
    }

    public string HardlockLabel => Hardlock switch
    {
        HardlockLevel.RootOnly => "ROOT",
        HardlockLevel.RootCeo => "ROOT/CEO",
        HardlockLevel.Delegable => "Delegable",
        _ => "None"
    };

    public string HardlockIcon => Hardlock switch
    {
        HardlockLevel.RootOnly => "Lock",
        HardlockLevel.RootCeo => "ShieldCrownOutline",
        HardlockLevel.Delegable => "ShieldOutline",
        _ => "Check"
    };

    public Brush HardlockBadgeBrush => Hardlock switch
    {
        HardlockLevel.RootOnly => (Brush)new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x1F)),
        HardlockLevel.RootCeo => (Brush)new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23)),
        HardlockLevel.Delegable => (Brush)new SolidColorBrush(Color.FromRgb(0x59, 0x6B, 0x8A)),
        _ => Brushes.Transparent
    };

    public Visibility HardlockBadgeVisibility =>
        Hardlock == HardlockLevel.None ? Visibility.Collapsed : Visibility.Visible;

    public Visibility CameraOnlyBadgeVisibility =>
        IsCameraOnly ? Visibility.Visible : Visibility.Collapsed;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
