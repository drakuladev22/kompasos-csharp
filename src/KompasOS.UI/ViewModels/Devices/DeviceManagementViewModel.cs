using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Devices;

/// <summary>
/// CİHAZ İDARƏETMƏSİ — qeydiyyatdan keçmiş kassa/admin PC-lərinin reyestri (#43).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="DeviceRegistrationUseCase"/> tam yazılmışdı — lisenziya
/// sayğacı, <c>PENDING_APPROVAL</c> yaradılması, mağaza sərhədi ilə təsdiq — və real
/// Postgres anbarı DI-da qoşulmuşdu. Lakin bütün UI ağacında onu çağıran BİR fayl belə yox
/// idi. Nəticədə yeni kassa PC-si qeydiyyatdan keçirdi, <c>PENDING_APPROVAL</c>-da ilişib
/// qalırdı və onu təsdiqləməyin YEGANƏ yolu bazaya əl ilə <c>UPDATE</c> yazmaq idi.
/// </para>
///
/// <para>
/// <b>Niyə bu, sadəcə «əlavə ekran» deyil:</b> təsdiqlənməmiş cihaz konfiqurasiya endirə
/// bilmir — yəni ekranın olmaması yeni filialın işə düşməsini TAMAMİLƏ bloklayırdı.
/// </para>
///
/// <para>
/// <b>Səlahiyyət:</b> use-case hər əməliyyatda (siyahı DAXİL olmaqla)
/// <c>can_manage_devices</c> tələb edir. Ekran onu təkrarlamır — «görmək = səlahiyyət»
/// qaydası marşrut qapısı ilə təmin olunur, məzmun qapısı isə use-case-dədir.
/// </para>
/// </summary>
public partial class DeviceManagementViewModel : ObservableObject
{
    private readonly DeviceRegistrationUseCase _devices;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DeviceManagementViewModel> _log;

    public ObservableCollection<DeviceRowViewModel> Devices { get; } = new();
    public ObservableCollection<StoreOption> Stores { get; } = new();

    [ObservableProperty] private DeviceRowViewModel? _selectedDevice;
    [ObservableProperty] private StoreOption? _selectedStore;
    [ObservableProperty] private string _blockReason = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Təsdiq gözləyən cihazların sayı — ekran başlığındakı sayğac.</summary>
    [ObservableProperty] private int _pendingCount;

    /// <summary>Lisenziya sayğacına düşən (ACTIVE) cihaz sayı.</summary>
    [ObservableProperty] private int _activeCount;

    private readonly IOnboardingConfigService? _onboarding;
    private readonly IAuditLog? _audit;

    public DeviceManagementViewModel(
        DeviceRegistrationUseCase devices,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<DeviceManagementViewModel> log,
        IOnboardingConfigService? onboarding = null,
        IAuditLog? audit = null)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _stores = stores ?? throw new ArgumentNullException(nameof(stores));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _onboarding = onboarding;
        _audit = audit;
    }

    // ─────────────────── QURAŞDIRMA PAKETİ (2026-09-28) ───────────────────
    //
    // Yeni kompüteri bu kompüterlə EYNİ açarlarla qurmaq üçün (bax Infrastructure InstallBundle).
    // Paket bağlantı parolunu, pepper-i və sirr açarını daşıyır — ona görə YALNIZ Root/CEO görür
    // (görmək = səlahiyyət) və hər yaradılma audit jurnalına düşür. Kod faylla BİRLİKDƏ göndərilməməlidir.

    /// <summary>Paket düyməsi yalnız Root və CEO üçün görünür.</summary>
    public bool CanCreateInstallBundle =>
        _onboarding is not null && _actor.ActorRole is SystemRole.Root or SystemRole.Ceo;

    /// <summary>Paketin yazılacağı fayl; ləğv — <c>null</c>.</summary>
    internal Func<string?> PickBundleFile { get; set; } = DefaultPickBundleFile;

    /// <summary>Kodu göstərir (bir dəfə) — paketdən AYRI çatdırılmalıdır.</summary>
    internal Action<string, string> ShowBundleCode { get; set; } = DefaultShowBundleCode;

    [RelayCommand]
    public async Task CreateInstallBundleAsync()
    {
        if (!CanCreateInstallBundle || _onboarding is null)
        {
            StatusMessage = "Quraşdırma paketini yalnız Root və ya CEO yarada bilər.";
            return;
        }

        var path = PickBundleFile();
        if (string.IsNullOrWhiteSpace(path)) return;

        IsBusy = true;
        try
        {
            var code = KompasOS.Infrastructure.Security.InstallBundle.GenerateCode();
            var bundle = await _onboarding.CreateInstallBundleAsync(code).ConfigureAwait(true);
            await System.IO.File.WriteAllBytesAsync(path, bundle).ConfigureAwait(true);
            if (_audit is not null)
                await _audit.WriteAsync("install_bundle.exported", _actor.ActorId, _actor.CurrentScope, null,
                    System.IO.Path.GetFileName(path)).ConfigureAwait(true);
            _log.LogInformation("INSTALL_BUNDLE_EXPORTED by={Actor}", _actor.ActorId);
            StatusMessage = $"Quraşdırma paketi yazıldı: {System.IO.Path.GetFileName(path)}. Kodu ayrıca çatdırın.";
            ShowBundleCode(code, path);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "INSTALL_BUNDLE_EXPORT_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Quraşdırma paketi yaradılmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string? DefaultPickBundleFile()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Quraşdırma paketini saxla",
            FileName = $"kompasos-qurasdirma-{DateTime.Now:yyyyMMdd}{KompasOS.Infrastructure.Security.InstallBundle.FileExtension}",
            Filter = $"KompasOS quraşdırma paketi (*{KompasOS.Infrastructure.Security.InstallBundle.FileExtension})|*{KompasOS.Infrastructure.Security.InstallBundle.FileExtension}",
            AddExtension = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static void DefaultShowBundleCode(string code, string path)
    {
        // Mübadilə buferinə də yazılır — 20 simvolu əl ilə köçürmək səhvə açıqdır.
        try { System.Windows.Clipboard.SetText(code); } catch (Exception) { /* bufer məşğuldur — kod ekranda qalır */ }
        KompasOS.UI.Views.Shared.KompasDialog.Show(
            $"Paket: {path}\n\nKod (bir dəfə göstərilir, buferə kopyalandı):\n\n{code}\n\n" +
            "Yeni kompüterdə: Ctrl+Shift+K → «Paketdən quraşdır» → faylı seçin → kodu yazın.\n" +
            "Faylı və kodu EYNİ kanalla göndərməyin — paketdə baza parolu və şifrə açarları var.",
            "Quraşdırma paketi");
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            // Cihaz reyestri bir şirkətin inventarıdır. Root sessiyasında «hansı şirkət?»
            // sualının cavabı yoxdur və cross-tenant siyahı izolyasiyanı pozardı.
            StatusMessage = "Cihaz reyestri bir şirkətin inventarıdır — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);
            await ReloadAsync(scope).ConfigureAwait(true);

            StatusMessage = Devices.Count == 0
                ? "Qeydiyyatdan keçmiş cihaz yoxdur."
                : $"{Devices.Count} cihaz — {PendingCount} təsdiq gözləyir.";
        }
        catch (UnauthorizedAccessException)
        {
            // Səlahiyyət xətası SÜKUTLA boş siyahıya çevrilmir: admin «cihaz yoxdur» ilə
            // «icazən yoxdur» arasındakı fərqi görməlidir.
            StatusMessage = "Bu ekran üçün «Cihazları idarə et» icazəsi tələb olunur.";
        }
        catch (NotSupportedException)
        {
            // Port dəstəklənmirsə (köhnə/in-memory anbar) açıq deyilir — boş siyahı
            // «cihaz yoxdur» kimi oxunardı və admin gözləməyə davam edərdi.
            StatusMessage = "Bu quraşdırmada cihaz reyestri dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "DEVICE_LIST_LOAD_FAILED");
            StatusMessage = "Cihaz siyahısı yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadStoresAsync(TenantScope scope)
    {
        var storeScope = _actor.CurrentStoreScope;
        var all = await _stores.ActiveStoresAsync(scope).ConfigureAwait(true);
        foreach (var kv in all.OrderBy(k => k.Value, StringComparer.CurrentCulture))
        {
            // Mağaza kəsimi BURADA da tətbiq olunur: use-case onsuz da rədd edərdi, lakin
            // əlçatmaz mağazanı siyahıda göstərmək istifadəçini «icazə yoxdur» divarına aparardı.
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreOption(kv.Key, kv.Value));
        }
        SelectedStore ??= Stores.FirstOrDefault();
    }

    private async Task ReloadAsync(TenantScope scope)
    {
        var rows = await _devices.ListAsync(scope, _actor.ActorId).ConfigureAwait(true);

        Devices.Clear();
        var storeNames = Stores.ToDictionary(s => s.Id, s => s.Name);
        foreach (var r in rows)
            Devices.Add(DeviceRowViewModel.From(r, storeNames));

        PendingCount = Devices.Count(d => d.IsPending);
        ActiveCount = Devices.Count(d => d.IsActive);
    }

    // ─────────────── əməliyyatlar ───────────────

    [RelayCommand]
    public async Task ApproveAsync()
    {
        if (SelectedDevice is not { IsPending: true } device)
        {
            StatusMessage = "Təsdiq üçün «Gözləyir» statusunda cihaz seçin.";
            return;
        }

        if (SelectedStore is null)
        {
            // Filialsız təsdiq DB CHECK-ini pozardı (`status <> 'ACTIVE' OR store_id IS NOT NULL`)
            // və admin izahsız SQL xətası görərdi.
            StatusMessage = "Cihazı təsdiqləmək üçün filial seçin.";
            return;
        }

        await RunAsync(
            () => _devices.ApproveAsync(
                _actor.CurrentStoreScope, device.Id, _actor.ActorId, SelectedStore.Id),
            okAz: $"«{device.DisplayName}» təsdiqləndi — {SelectedStore.Name}.",
            noopAz: "Cihaz təsdiqlənmədi — vəziyyəti dəyişmiş ola bilər, siyahını yeniləyin.",
            logKey: "DEVICE_APPROVE_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task BlockAsync()
    {
        if (SelectedDevice is not { } device)
        {
            StatusMessage = "Əvvəlcə cihaz seçin.";
            return;
        }

        if (BlockReason.Trim().Length < DeviceRegistrationUseCase.MinBlockReasonLength)
        {
            StatusMessage =
                $"Blok səbəbi ən azı {DeviceRegistrationUseCase.MinBlockReasonLength} simvol olmalıdır.";
            return;
        }

        await RunAsync(
            () => _devices.BlockAsync(_actor.CurrentScope, _actor.ActorId, device.Id, BlockReason),
            okAz: $"«{device.DisplayName}» bloklandı.",
            noopAz: "Cihaz bloklanmadı — artıq bloklu ola bilər.",
            logKey: "DEVICE_BLOCK_FAILED").ConfigureAwait(true);

        BlockReason = string.Empty;
    }

    [RelayCommand]
    public async Task ReactivateAsync()
    {
        if (SelectedDevice is not { IsBlocked: true } device)
        {
            StatusMessage = "Bərpa üçün «Bloklu» statusunda cihaz seçin.";
            return;
        }

        await RunAsync(
            () => _devices.ReactivateAsync(_actor.CurrentScope, _actor.ActorId, device.Id),
            okAz: $"«{device.DisplayName}» blokdan çıxarıldı.",
            noopAz: "Cihaz bərpa olunmadı — bloklu deyil.",
            logKey: "DEVICE_REACTIVATE_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task AcceptFingerprintAsync()
    {
        if (SelectedDevice is not { HasPendingFingerprint: true } device)
        {
            StatusMessage = "Gözləyən aparat izi olan cihaz seçin.";
            return;
        }

        await RunAsync(
            () => _devices.AcceptFingerprintAsync(_actor.CurrentScope, _actor.ActorId, device.Id),
            okAz: $"«{device.DisplayName}» üçün yeni aparat izi qəbul edildi.",
            noopAz: "Gözləyən aparat izi tapılmadı.",
            logKey: "DEVICE_FINGERPRINT_ACCEPT_FAILED").ConfigureAwait(true);
    }

    /// <summary>
    /// Əməliyyat qabığı — dörd komandanın ortaq hissəsi: icra, nəticəyə görə mesaj, siyahının
    /// yenilənməsi və xəta idarəsi.
    ///
    /// <para>
    /// <b><c>false</c> nəticə sükutla uğur sayılmır:</b> anbar «0 sətir dəyişdi» qaytaranda
    /// ekran «edildi» yazsaydı, admin cihazın işlədiyini görüb səbəbini axtarardı.
    /// </para>
    /// </summary>
    private async Task RunAsync(
        Func<Task<bool>> action, string okAz, string noopAz, string logKey)
    {
        try
        {
            IsBusy = true;
            var ok = await action().ConfigureAwait(true);
            StatusMessage = ok ? okAz : noopAz;
            await ReloadAsync(_actor.CurrentScope).ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu əməliyyat üçün «Cihazları idarə et» icazəsi tələb olunur.";
        }
        catch (ArgumentException ex)
        {
            // Validasiya mesajı use-case-dən gəlir və Azərbaycancadır — olduğu kimi göstərilir.
            StatusMessage = ex.Message;
        }
        catch (NotSupportedException)
        {
            StatusMessage = "Bu quraşdırmada əməliyyat dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Key}", logKey);
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    public sealed record StoreOption(Guid Id, string Name)
    {
        public override string ToString() => Name;
    }
}

/// <summary>Siyahının bir sətri — DB statusu istifadəçi dilinə burada çevrilir.</summary>
public sealed class DeviceRowViewModel
{
    private DeviceRowViewModel(DeviceListRow row, string storeName)
    {
        Id = row.Id;
        ShortCode = row.ShortCode;
        MachineName = row.MachineName;
        DeviceName = row.DeviceName;
        DeviceType = row.DeviceType;
        RawStatus = row.Status;
        StoreName = storeName;
        RegisteredAt = row.RegisteredAt;
        LastSeenAt = row.LastSeenAt;
        BlockReason = row.BlockReason;
        HasPendingFingerprint = row.HasPendingFingerprint;
    }

    public Guid Id { get; }
    public string ShortCode { get; }
    public string MachineName { get; }
    public string DeviceName { get; }
    public string DeviceType { get; }
    public string RawStatus { get; }
    public string StoreName { get; }
    public DateTimeOffset RegisteredAt { get; }
    public DateTimeOffset? LastSeenAt { get; }
    public string BlockReason { get; }
    public bool HasPendingFingerprint { get; }

    public bool IsPending => string.Equals(RawStatus, "PENDING_APPROVAL", StringComparison.OrdinalIgnoreCase);
    public bool IsActive => string.Equals(RawStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase);
    public bool IsBlocked => string.Equals(RawStatus, "BLOCKED", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ekranda görünən ad — cihaz adı boşdursa maşın adı, o da boşdursa qısa kod.</summary>
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(DeviceName) ? DeviceName
        : !string.IsNullOrWhiteSpace(MachineName) ? MachineName
        : ShortCode;

    public string StatusAz => RawStatus.ToUpperInvariant() switch
    {
        "PENDING_APPROVAL" => "Gözləyir",
        "ACTIVE" => "Aktiv",
        "BLOCKED" => "Bloklu",
        // Naməlum status GİZLƏDİLMİR: sxem dəyişsə ekran boş söz yox, xam dəyəri göstərsin.
        _ => RawStatus,
    };

    /// <summary>«Heç vaxt» — <c>null</c> son görünmə tarixi üçün, boş xana əvəzinə.</summary>
    public string LastSeenText => LastSeenAt is { } t ? t.LocalDateTime.ToString("dd.MM.yyyy HH:mm") : "Heç vaxt";

    public string RegisteredText => RegisteredAt.LocalDateTime.ToString("dd.MM.yyyy");

    public static DeviceRowViewModel From(DeviceListRow row, IReadOnlyDictionary<Guid, string> storeNames)
    {
        var name = row.StoreId is Guid s && storeNames.TryGetValue(s, out var n) ? n
            : row.StoreId is null ? "—"
            // Filial adı tapılmadı: ID-nin qısa forması göstərilir ki, sətir «boş filial»
            // kimi görünüb yanlış qərara aparmasın.
            : $"Filial-{row.StoreId.Value.ToString()[..8]}";
        return new DeviceRowViewModel(row, name);
    }
}
