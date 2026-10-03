using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Controls.HaulixShell;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Backup;

/// <summary>
/// «Ehtiyat Nüsxə» ekranı — quraşdırma (qovluq + bərpa şifrəsi), vəziyyət, nüsxə yaratma və
/// faylın tam yoxlaması. Yalnız Root/CEO (<see cref="Permission.CanManageBackups"/> + rol
/// pilləsi <see cref="BackupAccessUseCase"/>-də).
///
/// <para>
/// <b>Bərpa düyməsi YOXDUR</b> (sahibin qərarı, 2026-09-27: «əvvəl nüsxə, sonra bərpa»).
/// Köhnə «Bərpa et» yalnız tarixi möhürləyirdi və heç nə qaytarmırdı — saxta düymə silinib,
/// yerinə nüsxəni ŞİFRƏ İLƏ açıb yoxlayan «Yoxla» gəlib. Bərpa yeni bazaya yükləmə kimi
/// növbəti mərhələdədir və ekran bunu açıq deyir.
/// </para>
///
/// <para>
/// <b>Dialoqlar ötürülə bilən funksiyalardır</b> (<see cref="PickFolder"/>,
/// <see cref="AskNewPassword"/>, <see cref="AskExistingPassword"/>, <see cref="Confirm"/>):
/// testlər ViewModel-i pəncərə açmadan sürə bilsin. Defolt dəyərlər real dialoqlardır.
/// </para>
/// </summary>
public partial class BackupAccessViewModel : ObservableObject
{
    private readonly BackupAccessUseCase _backups;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<BackupAccessViewModel> _log;

    public ObservableCollection<BackupRow> Points { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "Yüklənir…";
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSetup))]
    [NotifyCanExecuteChangedFor(nameof(CreateNowCommand), nameof(ChangeFolderCommand), nameof(ChangePasswordCommand), nameof(ConfigureCommand))]
    private bool _isConfigured;

    /// <summary>
    /// Ekran ümumiyyətlə işləyə bilmirsə səbəb (məs. 026 miqrasiyası yoxdur); işləyirsə <c>null</c>.
    /// Bu halda «Quraşdır» kartı YOX, səbəb kartı göstərilir və bütün əmrlər bağlıdır — əks halda
    /// istifadəçi qovluq və şifrə yazıb yalnız sonda eyni xətanı alırdı (canlı yoxlama 2026-09-27).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnavailable), nameof(ShowsSetup))]
    [NotifyCanExecuteChangedFor(nameof(CreateNowCommand), nameof(ChangeFolderCommand), nameof(ChangePasswordCommand), nameof(ConfigureCommand))]
    private string? _unavailableReason;

    [ObservableProperty] private string _folderPath = string.Empty;
    [ObservableProperty] private string _keyFingerprint = string.Empty;
    [ObservableProperty] private string _lastSuccessText = "heç vaxt";
    [ObservableProperty] private string? _lastErrorText;
    [ObservableProperty] private bool _folderWritable;
    [ObservableProperty] private string _folderStatusText = string.Empty;
    [ObservableProperty] private bool _isStale;

    // ── Drive-a ikinci nüsxə (2026-10-03) ──

    /// <summary>Açar — istifadəçi dəyişəndə <see cref="OnIsDriveEnabledChanged"/> yadda saxlayır.</summary>
    [ObservableProperty] private bool _isDriveEnabled;

    /// <summary>Açarı dəyişmək olarmı: Drive hazırdırsa açmaq, açıqdırsa HƏMİŞƏ bağlamaq.</summary>
    [ObservableProperty] private bool _canChangeDrive;

    [ObservableProperty] private string _driveStatusText = string.Empty;

    /// <summary>Açar niyə açıla bilmir; açıla bilirsə <c>null</c>.</summary>
    [ObservableProperty] private string? _driveReasonText;

    /// <summary>Bazadan gələn vəziyyət yazılarkən «istifadəçi dəyişdi» kimi qəbul edilməsin.</summary>
    private bool _applyingDriveStatus;

    /// <summary>Son açar dəyişikliyi — testlər gözləsin deyə.</summary>
    internal Task? PendingDriveChange { get; private set; }

    /// <summary>Son fon yükləməsi — testlər gözləsin deyə.</summary>
    internal Task? PendingDriveUpload { get; private set; }

    public bool IsUnavailable => UnavailableReason is not null;

    /// <summary>«Quraşdır» kartı — yalnız ekran işləyə bilir, amma hələ quraşdırılmayıbsa.</summary>
    public bool ShowsSetup => !IsConfigured && !IsUnavailable;
    public bool HasLastError => !string.IsNullOrWhiteSpace(LastErrorText);

    partial void OnLastErrorTextChanged(string? value) => OnPropertyChanged(nameof(HasLastError));

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranın sorğularının getdiyi şirkət — login-dən gələn həqiqi scope (əvvəl sabit
    /// <c>Guid.Empty</c> idi və oxu yolları həmişə boş qaytarırdı). Setter test üçündür.
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    /// <summary>Qovluq seçimi; ləğv — <c>null</c>.</summary>
    internal Func<string?, string?> PickFolder { get; set; } = DefaultPickFolder;

    /// <summary>Yeni bərpa şifrəsi (iki sahə); ləğv — <c>null</c>.</summary>
    internal Func<string, string, string?> AskNewPassword { get; set; } = SecretInputWindow.PromptRecoveryPassword;

    /// <summary>Mövcud bərpa şifrəsi (tək sahə); ləğv — <c>null</c>.</summary>
    internal Func<string, string, string?> AskExistingPassword { get; set; } = SecretInputWindow.PromptExistingRecoveryPassword;

    /// <summary>Bəli/Xeyr təsdiqi.</summary>
    internal Func<string, string, bool> Confirm { get; set; } = DefaultConfirm;

    /// <summary>Nəticə dialoqu (uğur/xəta).</summary>
    internal Action<string, string, bool> Report { get; set; } = DefaultReport;

    public BackupAccessViewModel(
        BackupAccessUseCase backups,
        ICurrentActorContext actor,
        ILogger<BackupAccessViewModel> log)
    {
        _backups = backups;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            BusyText = "Yüklənir…";
            IsBusy = true;
            var actor = SynthActor();
            ApplyStatus(await _backups.GetStatusAsync(ScopeTenantId, actor));
            await LoadDriveStatusAsync(actor);
            UnavailableReason = null;

            // Etiket yerli günə görədir (görüntü; biznes qərarı deyil — CLAUDE.md «Vaxt» istisnası).
            var list = await _backups.RestorePointsAsync(ScopeTenantId, actor,
                localOffset: TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow));
            Points.Clear();
            foreach (var p in list) Points.Add(new BackupRow(p));

            StatusMessage = !IsConfigured
                ? "Ehtiyat nüsxə quraşdırılmayıb — «Quraşdır» ilə qovluq və bərpa şifrəsi təyin edin."
                : Points.Count > 0
                    ? $"{Points.Count} nüsxə mövcuddur."
                    : "Hələ nüsxə yoxdur — «İndi Nüsxə Yarat» ilə birincini alın.";
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.LogInformation(ex, "Backup ekranına giriş rədd edildi");
            StatusMessage = "İcazə yoxdur: yalnız Root və CEO bu ekranı istifadə edə bilər.";
        }
        catch (BackupSchemaMissingException ex)
        {
            // Kart səbəbi deyir; alt sətirdə təkrarlamaq səs-küy olardı.
            _log.LogWarning(ex, "Ehtiyat nüsxə ekranı hazır deyil — sxem yoxdur");
            IsConfigured = false;
            Points.Clear();
            UnavailableReason = ex.Message;
            StatusMessage = null;
        }
        catch (BackupException ex)
        {
            // Səbəb olduğu kimi göstərilir, ümumi xəta yox.
            _log.LogWarning(ex, "Ehtiyat nüsxə ekranı hazır deyil");
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Ehtiyat nüsxə ekranı yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex, "Ehtiyat nüsxə məlumatı yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    private void ApplyStatus(BackupStatus status)
    {
        IsConfigured = status.IsConfigured;
        if (status.Settings is not { } s)
        {
            FolderPath = string.Empty;
            KeyFingerprint = string.Empty;
            LastSuccessText = "heç vaxt";
            LastErrorText = null;
            FolderWritable = false;
            FolderStatusText = string.Empty;
            IsStale = false;
            return;
        }

        FolderPath = s.FolderPath;
        KeyFingerprint = s.KeyFingerprint;
        LastSuccessText = s.LastSuccessAt is DateTimeOffset at ? Local(at) : "heç vaxt";
        LastErrorText = s.LastError is { Length: > 0 } error && s.LastErrorAt is DateTimeOffset errorAt
            && (s.LastSuccessAt is null || errorAt > s.LastSuccessAt)
            ? $"{Local(errorAt)} — {error}"
            : null;
        FolderWritable = status.Folder?.IsWritable == true;
        FolderStatusText = FolderWritable
            ? "Qovluq bu kompüterdən yazıla bilir."
            : $"Qovluq bu kompüterdən əlçatan deyil: {status.Folder?.Problem}. Nüsxəni qovluğa çıxışı olan kompüter alacaq.";
        IsStale = status.IsStale;
    }

    /// <summary>
    /// Drive bölməsi ƏLAVƏDİR: oxu sınsa ekranın qalanı işləməyə davam edir, səbəb bölmədə görünür.
    /// </summary>
    private async Task LoadDriveStatusAsync(Employee actor)
    {
        BackupDriveStatus? status = null;
        string? failure = null;
        if (IsConfigured)
        {
            try { status = await _backups.GetDriveStatusAsync(ScopeTenantId, actor); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "BACKUP_DRIVE_STATUS_FAILED");
                failure = "Drive vəziyyəti oxunmadı: " + UserFacingError.Describe(ex);
            }
        }

        _applyingDriveStatus = true;
        try
        {
            IsDriveEnabled = status?.Enabled == true;
            CanChangeDrive = status is not null && (status.CanEnable || status.Enabled);
            DriveStatusText = status switch
            {
                null => string.Empty,
                { Enabled: true } => $"Hər nüsxə Drive-a da yüklənir: {status.AccountEmail ?? "qoşulu hesab"}.",
                { CanEnable: true } => $"Bağlıdır. Qoşulu hesab: {status.AccountEmail}.",
                _ => string.Empty,
            };
            DriveReasonText = failure ?? status?.ReasonAz;
        }
        finally { _applyingDriveStatus = false; }
    }

    partial void OnIsDriveEnabledChanged(bool value)
    {
        if (_applyingDriveStatus) return;
        PendingDriveChange = ChangeDriveCopyAsync(value);
    }

    private async Task ChangeDriveCopyAsync(bool enabled)
    {
        try
        {
            BusyText = enabled ? "Drive nüsxəsi açılır…" : "Drive nüsxəsi bağlanır…";
            IsBusy = true;
            await _backups.SetDriveCopyAsync(ScopeTenantId, SynthActor(), enabled);
            IsBusy = false;
            StatusMessage = enabled
                ? "Drive nüsxəsi açıldı — ən son nüsxə indi yüklənir."
                : "Drive nüsxəsi bağlandı — yeni nüsxələr Drive-a getməyəcək.";
            if (enabled) StartDriveUpload();
        }
        catch (Exception ex) { Fail(ex, "Drive nüsxəsi dəyişdirilmədi"); }
        finally { IsBusy = false; }
        await LoadAsync();
    }

    /// <summary>
    /// Yükləmə FONDA gedir — ekran onu gözləmir (spec §6.1); bitəndə siyahı yenilənir və nəticə
    /// sətirdə görünür. İstisna burada tutulur, fire-and-forget tapşırığı sükutla itmir.
    /// </summary>
    private void StartDriveUpload() => PendingDriveUpload = UploadToDriveAsync();

    private async Task UploadToDriveAsync()
    {
        try
        {
            var result = await _backups.UploadToDriveNowAsync(ScopeTenantId, SynthActor());
            if (result.Failed > 0)
                StatusMessage = "Drive-a yükləmə alınmadı — səbəb nüsxənin sətrindədir.";
            else if (result.Uploaded > 0)
                StatusMessage = $"Drive-a yükləndi: {result.Uploaded} nüsxə.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_UPLOAD_NOW_FAILED");
            StatusMessage = "Drive-a yükləmə alınmadı: " + UserFacingError.Describe(ex);
        }
        await LoadAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private bool CanManage() =>
        (_actor.ActorRole == SystemRole.Root || _actor.ActorRole == SystemRole.Ceo)
        && _actor.HasPermission(Permission.CanManageBackups);

    private bool CanConfigure() => CanManage() && !IsConfigured && !IsUnavailable;
    private bool CanUseConfigured() => CanManage() && IsConfigured && !IsUnavailable;

    /// <summary>İlk quraşdırma: qovluq → bərpa şifrəsi (iki dəfə) → açar cütü.</summary>
    [RelayCommand(CanExecute = nameof(CanConfigure))]
    private async Task ConfigureAsync()
    {
        try
        {
            var folder = PickFolder("Nüsxələrin saxlanacağı qovluğu seçin (şəbəkə qovluğu və ya xarici disk)");
            if (string.IsNullOrWhiteSpace(folder)) return;

            var password = AskNewPassword(
                "Bərpa şifrəsi",
                "Nüsxələr bu şifrə ilə açılır. ŞİFRƏ İTSƏ NÜSXƏLƏRİ HEÇ KİM AÇA BİLMƏZ — proqramın hazırlayıcısı da. " +
                "Onu kağıza yazıb seyfdə və ya parol menecerində saxlayın.");
            if (string.IsNullOrEmpty(password)) return;

            BusyText = "Açarlar yaradılır…";
            IsBusy = true;
            await _backups.ConfigureAsync(ScopeTenantId, SynthActor(), folder, password);
            IsBusy = false;
            Report("Ehtiyat nüsxə quraşdırıldı",
                $"Qovluq: {folder}\nGecə nüsxəsi hər gün avtomatik alınacaq. İndi birinci nüsxəni «İndi Nüsxə Yarat» ilə ala bilərsiniz.",
                false);
            await LoadAsync();
        }
        catch (Exception ex) { Fail(ex, "Quraşdırma alınmadı"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanUseConfigured))]
    private async Task ChangeFolderAsync()
    {
        try
        {
            var folder = PickFolder("Yeni nüsxə qovluğunu seçin");
            if (string.IsNullOrWhiteSpace(folder)) return;
            BusyText = "Qovluq yoxlanılır…";
            IsBusy = true;
            await _backups.ChangeFolderAsync(ScopeTenantId, SynthActor(), folder);
            IsBusy = false;
            Report("Qovluq dəyişdirildi",
                $"Yeni nüsxələr bu qovluğa yazılacaq: {folder}\nKöhnə nüsxələr əvvəlki qovluqda qalır.", false);
            await LoadAsync();
        }
        catch (Exception ex) { Fail(ex, "Qovluq dəyişdirilmədi"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanUseConfigured))]
    private async Task ChangePasswordAsync()
    {
        try
        {
            var current = AskExistingPassword("Cari bərpa şifrəsi", "Şifrəni dəyişmək üçün əvvəlcə cari şifrəni daxil edin.");
            if (string.IsNullOrEmpty(current)) return;
            var next = AskNewPassword("Yeni bərpa şifrəsi",
                "Baza sağ olduqca yeni şifrə köhnə nüsxələri də açır. Baza itsə, köhnə fayl onun yarandığı andakı şifrə ilə açılır — köhnə şifrəni də saxlayın.");
            if (string.IsNullOrEmpty(next)) return;

            BusyText = "Şifrə dəyişdirilir…";
            IsBusy = true;
            await _backups.ChangePasswordAsync(ScopeTenantId, SynthActor(), current, next);
            IsBusy = false;
            Report("Bərpa şifrəsi dəyişdirildi", "Yeni nüsxələr yeni şifrə ilə açılacaq.", false);
        }
        catch (BackupWrongPasswordException) { Report("Şifrə dəyişdirilmədi", "Cari bərpa şifrəsi səhvdir.", true); }
        catch (Exception ex) { Fail(ex, "Şifrə dəyişdirilmədi"); }
        finally { IsBusy = false; }
    }

    /// <summary>«İndi Nüsxə Yarat» — bu kompüterdən, dərhal.</summary>
    [RelayCommand(CanExecute = nameof(CanUseConfigured))]
    private async Task CreateNowAsync()
    {
        if (!Confirm("İndi Nüsxə Yarat",
                "Şirkətin bütün məlumatının nüsxəsi indi, bu kompüterdən alınsın? Gecə nüsxəsindən ƏLAVƏ olacaq.")) return;
        try
        {
            BusyText = "Nüsxə alınır və yoxlanılır…";
            IsBusy = true;
            var record = await _backups.CreateNowAsync(ScopeTenantId, SynthActor());
            IsBusy = false;
            StatusMessage = $"Nüsxə alındı və yoxlanıldı: {Path.GetFileName(record.StorageRef)} ({BackupRow.SizeText(record.SizeBytes)}).";
            Report("Nüsxə alındı",
                $"{Path.GetFileName(record.StorageRef)}\n{BackupRow.SizeText(record.SizeBytes)} — fayl yazıldıqdan sonra oxunub yoxlanıldı.",
                false);
            await LoadAsync();
            if (IsDriveEnabled) StartDriveUpload();
        }
        catch (Exception ex) { Fail(ex, "Nüsxə alınmadı"); await LoadAsync(); }
        finally { IsBusy = false; }
    }

    /// <summary>Faylı bərpa şifrəsi ilə sona qədər açır və hər cədvəli yoxlayır.</summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task VerifyAsync(BackupRow? row)
    {
        if (row is null) return;
        try
        {
            var password = AskExistingPassword("Nüsxəni yoxla",
                $"{row.LabelAz} nüsxəsi bərpa şifrəsi ilə açılıb hər cədvəl yoxlanılacaq. Heç nə dəyişdirilmir.");
            if (string.IsNullOrEmpty(password)) return;

            BusyText = "Nüsxə açılır və yoxlanılır…";
            IsBusy = true;
            var result = await _backups.VerifyAsync(ScopeTenantId, SynthActor(), row.Point.Record, password);
            IsBusy = false;

            if (result.IsIntact)
                Report("Nüsxə sağlamdır",
                    $"{result.TableCount} cədvəl, {result.RowCount.ToString("N0", CultureInfo.InvariantCulture)} sətir — hamısı yoxlanıldı.\n" +
                    $"Məlumatın anı: {Local(result.SnapshotAtUtc)}.\nŞifrə doğrudur — bu nüsxə açıla bilir.",
                    false);
            else
                Report("Nüsxədə problem var", string.Join("\n", result.Problems), true);
        }
        catch (BackupWrongPasswordException) { Report("Nüsxə açılmadı", "Bərpa şifrəsi bu nüsxəni açmır.", true); }
        catch (Exception ex) { Fail(ex, "Yoxlama alınmadı"); }
        finally { IsBusy = false; }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        return Employee.ForAuthorization(_actor.ActorId, ScopeTenantId, position);
    }

    private void Fail(Exception ex, string title)
    {
        _log.LogWarning(ex, "BACKUP_SCREEN_FAILED {Title}", title);
        var message = ex is BackupException or ArgumentException ? ex.Message : UserFacingError.Describe(ex);
        StatusMessage = $"{title}: {message}";
        Report(title, message, true);
    }

    private static string Local(DateTimeOffset at) =>
        at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string? DefaultPickFolder(string? title)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title ?? "Qovluq seçin", Multiselect = false };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    private static bool DefaultConfirm(string title, string message) =>
        KompasDialog.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    private static void DefaultReport(string title, string message, bool isProblem) =>
        KompasDialog.Show(message, title, MessageBoxButton.OK,
            isProblem ? MessageBoxImage.Warning : MessageBoxImage.Information);
}

/// <summary>Siyahıdakı bir nüsxə.</summary>
public sealed class BackupRow
{
    public BackupRow(RestorePoint p)
    {
        Point = p;
        LabelAz = p.LabelAz;
        FileName = p.Record.StorageRef.StartsWith("pending://", StringComparison.OrdinalIgnoreCase)
            ? "—"
            : Path.GetFileName(p.Record.StorageRef);
        StorageRef = p.Record.StorageRef;
        Size = SizeText(p.Record.SizeBytes);
        TypeText = p.Record.BackupType switch
        {
            BackupType.Manual => "Manual",
            BackupType.PreMigration => "Miqrasiyadan əvvəl",
            _ => "Gecə",
        };
        (FileStateText, FileStateKind) = p.FileState switch
        {
            BackupFileState.Present => ("Fayl yerindədir", StatusKind.Aktiv),
            BackupFileState.Missing => ("Fayl bu kompüterdən görünmür", StatusKind.Diqqət),
            BackupFileState.SizeMismatch => ("Fayl zədələnib (ölçü uyğun deyil)", StatusKind.Problem),
            _ => ("Köhnə qeyd — fayl heç vaxt yazılmayıb", StatusKind.Problem),
        };
        // İcazə DEYİL, fayl VƏZİYYƏTİDİR (fayl bu kompüterdən görünürmü) — ona görə «Can…» adı yox.
        IsVerifiable = p.FileState == BackupFileState.Present;
        DriveText = BackupDrivePolicy.DescribeAz(p.Drive);
        DriveKind = p.Drive switch
        {
            { State: BackupDriveCopyState.Uploaded } => StatusKind.Aktiv,
            { State: BackupDriveCopyState.Pending, LastError: { Length: > 0 } } => StatusKind.Problem,
            { State: BackupDriveCopyState.Pending } => StatusKind.Diqqət,
            _ => StatusKind.Məlumat,
        };
        HasDrive = DriveText.Length > 0;
    }

    public RestorePoint Point { get; }
    public string LabelAz { get; }
    public string FileName { get; }
    public string StorageRef { get; }
    public string Size { get; }
    public string TypeText { get; }
    public string FileStateText { get; }
    public StatusKind FileStateKind { get; }
    public bool IsVerifiable { get; }
    public string DriveText { get; }
    public StatusKind DriveKind { get; }
    public bool HasDrive { get; }

    public static string SizeText(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} MB"
            : $"{Math.Max(1, bytes / 1024)} KB";
}
