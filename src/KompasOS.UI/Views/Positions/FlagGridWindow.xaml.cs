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
        var isSystem = target.IsSystem;
        SaveButton.IsEnabled = !isSystem;
        StatusText.Text = isSystem
            ? "Sistem rolu: hardlock qadağaları göstərilir, dəyişiklik icazə verilmir."
            : "Toggle-ları dəyişib «Yadda saxla» ilə tətbiq edin. Struktur qadağalar (kilid ikonları) UI-də açıla bilməz.";

        BuildCategories(target);
        DataContext = this;
        Owner = Application.Current?.MainWindow;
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
        var isEditableRole = !target.IsSystem;
        var actorRole = _actorPosition.EffectiveSystemRole;
        var isRootActor = actorRole == SystemRole.Root;
        var isCeoActor = actorRole == SystemRole.Ceo;
        var isCameraTypeTarget = target.IsCameraType;
        var isStoreTierTarget = target.IsStoreTier
            || target.EffectiveSystemRole == SystemRole.StoreManager
            || target.EffectiveSystemRole == SystemRole.Seller;

        var groups = new (string Az, string[] Match)[]
        {
            ("İşçi", new[] { "employee", "leave", "shift", "task", "attendance", "position",
                              "role", "performance", "transfer", "review", "attrition",
                              "pin", "password", "session", "incident", "documents" }),
            ("Cərimə", new[] { "fine", "pos_thresholds", "return", "verify_returns",
                                "override_return", "dual_control", "publish_fines",
                                "sales_points", "campaign" }),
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

            // Editability qərarı: sistem rolu → oxu-yönlü;
            // hardlock RootOnly → yalnız Root aça bilər;
            // hardlock RootCeo → Root/Ceo aça bilər;
            // camera-only + store-tier hədəf → strukturi qadağa.
            string? disabledReason = null;
            var editable = isEditableRole;
            if (!editable) disabledReason = "Sistem rolu — hardlock oxu-yönlü.";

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
            if (editable && desc.IsCameraOnly && !isCameraTypeTarget)
            {
                editable = false;
                disabledReason = "Struktur qadağa (anti-fraud) — kamera-only flag yalnız kamera-tipli rolda.";
            }
            if (editable && desc.IsCameraOnly && isStoreTierTarget)
            {
                editable = false;
                disabledReason = "Struktur qadağa (anti-fraud) — mağaza-pilləli rolda kamera-only flag ola bilməz.";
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

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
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
                DialogResult = ChangesApplied;
                return;
            }
            MessageBox.Show(string.Join(Environment.NewLine, errors),
                "Bəzi dəyişikliklər uğursuz oldu",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = ChangesApplied;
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
        IsCameraOnly = descriptor.IsCameraOnly;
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
