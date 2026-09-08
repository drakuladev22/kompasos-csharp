using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Announcements;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Announcements;

/// <summary>
/// Elan yaratma/geri çəkmə ekranı — <see cref="Permission.CanBroadcastAnnouncements"/>.
///
/// <para>
/// <b>«Görmək = səlahiyyət»:</b> route qeydiyyatı bu bayrağı tələb edir, yəni icazəsi
/// olmayan üçün nə menyu elementi, nə də ekran mövcuddur. <see cref="IsDenied"/> həmin
/// qapının İKİNCİ qatıdır (birbaşa naviqasiya cəhdi) — sahələr «deaktiv» edilmir, ümumiyyətlə
/// göstərilmir.
/// </para>
/// <para>
/// <b>SİLMƏ YOXDUR:</b> elan yalnız geri çəkilir (<c>is_active = false</c>) — işçilər onu
/// artıq görmüş ola bilər, sətir isə audit izidir.
/// </para>
/// <para>
/// <b>Validasiya QƏRARLARI burada verilmir:</b> başlıq/mətn uzunluğu aqreqatın invariantıdır
/// (<see cref="Announcement.MinTitleLength"/>), tarix aralığının düzgünlüyü DB CHECK-inin
/// güzgüsüdür. Ekran yalnız nəticəni MƏTN kimi göstərir.
/// </para>
/// </summary>
public partial class AnnouncementsViewModel : ObservableObject
{
    /// <summary>
    /// İdarəetmə siyahısının tavanı. Ekran sürüşdürülür, lakin bütün tarixçəni gətirmək
    /// mənasızdır — köhnə elanlar üçün audit jurnalı var.
    /// </summary>
    private const int ListLimit = 100;

    /// <summary>
    /// Tarix sahələri bağlı olduqda ekranda görünən SƏBƏB. Sükutla tarixsiz yazmaq
    /// qadağandır — istifadəçi niyə işləmədiyini bilməlidir.
    /// </summary>
    internal const string MigrationMissingNotice =
        "Bayram aralığı üçün 002 miqrasiyası icra edilməyib " +
        // Repo-daxili qovluq YOLU çıxarıldı: quraşdırılmış məhsulda fayl `{app}\migrations`
        // altındadır, yəni göstərilən yol istifadəçidə MÖVCUD DEYİL. Fayl ADI qalır —
        // miqrasiyanı tətbiq edən operator üçün faydalı olan məhz odur.
        "(002-announcement-date-range.sql). " +
        "Tarixsiz elanlar işləyir; başlanğıc/bitmə tarixi seçilə bilmir.";

    private readonly AnnouncementUseCase _announcements;
    private readonly IStoreRepository _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<AnnouncementsViewModel> _log;

    public AnnouncementsViewModel(
        AnnouncementUseCase announcements,
        IStoreRepository stores,
        ICurrentActorContext actor,
        ILogger<AnnouncementsViewModel> log)
    {
        _announcements = announcements;
        _stores = stores;
        _actor = actor;
        _log = log;
    }

    // ─────────────────────────── vəziyyət ───────────────────────────

    public ObservableCollection<AnnouncementRow> Items { get; } = new();

    /// <summary>Hədəf filial seçiciləri — «Bütün filiallar» işarələnəndə istifadə olunmur.</summary>
    public ObservableCollection<StoreTargetOption> StoreTargets { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>İcazə yoxdur — ekranın MƏZMUNU render olunmur (deaktiv görünüş deyil).</summary>
    [ObservableProperty] private bool _isDenied;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    private bool _hasLoaded;

    public bool HasItems => Items.Count > 0;

    // ─────────────────────────── yaratma forması ───────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private string _draftTitle = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private string _draftMessage = string.Empty;

    /// <summary>
    /// <c>true</c> → <see cref="AnnouncementScope.All"/> (hədəf sətri YAZILMIR — mövcud
    /// <c>announcement_targets</c> semantikası: ALL əhatəsinə hədəf əlavə edilə bilməz).
    /// </summary>
    [ObservableProperty] private bool _targetsAllStores = true;

    [ObservableProperty] private DateTime? _draftStartsOn;
    [ObservableProperty] private DateTime? _draftEndsOn;

    /// <summary><c>starts_on/ends_on</c> sütunları bazada varmı — açılışda BİR DƏFƏ soruşulur.</summary>
    [ObservableProperty] private bool _supportsDateRange;

    /// <summary>Tarix sahələri bağlıdırsa səbəb; açıqdırsa boş.</summary>
    [ObservableProperty] private string? _dateRangeNotice;

    // ─────────────────────────── yükləmə ───────────────────────────

    public async Task LoadAsync()
    {
        if (!_actor.IsAuthenticated || !_actor.HasPermission(Permission.CanBroadcastAnnouncements))
        {
            IsDenied = true;
            Items.Clear();
            StoreTargets.Clear();
            StatusMessage = "Bu bölmə üçün səlahiyyətiniz yoxdur.";
            return;
        }
        IsDenied = false;

        if (_actor.CurrentScope.IsRoot)
        {
            // Vendor Root sessiyasının konkret şirkəti yoxdur — elan həmişə bir şirkətə yayılır.
            Items.Clear();
            StoreTargets.Clear();
            StatusMessage = "Elanlar hər şirkət üçün ayrıdır — vendor Root sessiyasında şirkət seçimi tələb olunur.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            await ProbeDateRangeAsync();
            await LoadStoresAsync();
            await LoadListAsync();

            HasLoaded = true;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ANNOUNCEMENTS_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Elanlar yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Sxem probu. Xəta halında sahələr AÇIQ QALMIR — bilinməyən vəziyyətdə tarix seçdirib
    /// sonra yazını rədd etmək istifadəçini boş yerə işlədərdi.
    /// </summary>
    private async Task ProbeDateRangeAsync()
    {
        try
        {
            SupportsDateRange = await _announcements.SupportsDateRangeAsync();
            DateRangeNotice = SupportsDateRange ? null : MigrationMissingNotice;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ANNOUNCEMENT_DATE_RANGE_PROBE_FAILED");
            SupportsDateRange = false;
            DateRangeNotice = UserFacingError.Describe(ex, "Bayram aralığı sahələri açıla bilmədi");
        }

        if (!SupportsDateRange)
        {
            DraftStartsOn = null;
            DraftEndsOn = null;
        }
    }

    private async Task LoadStoresAsync()
    {
        StoreTargets.Clear();
        // Yalnız AKTİV filiallar hədəf ola bilər — bağlanmış filiala elan yaymaq mənasızdır.
        var stores = await _stores.ListAsync(_actor.CurrentScope, includeInactive: false);
        foreach (var s in stores.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            StoreTargets.Add(new StoreTargetOption(s.Id, s.Name));
    }

    private async Task LoadListAsync()
    {
        var list = await _announcements.ListForManagementAsync(_actor.CurrentScope.TenantId, ListLimit);
        Items.Clear();
        foreach (var a in list) Items.Add(new AnnouncementRow(a, StoreNameOf));
        OnPropertyChanged(nameof(HasItems));

        StatusMessage = Items.Count == 0
            ? "Hələ elan yaradılmayıb."
            : $"{Items.Count} elan (geri çəkilmişlər daxil).";
    }

    private string StoreNameOf(Guid storeId)
    {
        var match = StoreTargets.FirstOrDefault(s => s.Id == storeId);
        // Ad tapılmadısa UYDURULMUR — filial deaktiv edilmiş ola bilər.
        return match?.Name ?? storeId.ToString()[..8];
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    // ─────────────────────────── əmrlər ───────────────────────────

    private bool CanCreate() =>
        !IsBusy
        && !IsDenied
        && DraftTitle.Trim().Length >= Announcement.MinTitleLength
        && DraftMessage.Trim().Length >= Announcement.MinMessageLength;

    /// <summary>
    /// Elanı yayır. Hədəf seçimi <see cref="TargetsAllStores"/>-a görə qurulur:
    /// «bütün filiallar» halında hədəf sətri YAZILMIR (ALL əhatəsi), əks halda seçilmiş
    /// filiallar <c>announcement_targets</c>-ə düşür.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        if (IsDenied) return;

        var targets = TargetsAllStores
            ? null
            : StoreTargets.Where(s => s.IsSelected).Select(s => s.Id).ToArray();

        if (!TargetsAllStores && (targets is null || targets.Length == 0))
        {
            StatusMessage = "Ən azı bir filial seçin (və ya «Bütün filiallar»ı işarələyin).";
            return;
        }

        var startsOn = ToDateOnly(DraftStartsOn);
        var endsOn = ToDateOnly(DraftEndsOn);
        if (!SupportsDateRange && (startsOn is not null || endsOn is not null))
        {
            StatusMessage = MigrationMissingNotice;
            return;
        }

        try
        {
            IsBusy = true;
            var result = await _announcements.BroadcastAsync(
                _actor.CurrentStoreScope,
                _actor.CurrentScope.TenantId,
                _actor.ActorId,
                DraftTitle.Trim(),
                DraftMessage.Trim(),
                TargetsAllStores ? AnnouncementScope.All : AnnouncementScope.StoreList,
                targets,
                default,
                startsOn,
                endsOn);

            StatusMessage = DescribeOutcome(result.Outcome);
            if (result.Outcome != AnnouncementOutcome.Ok) return;

            DraftTitle = string.Empty;
            DraftMessage = string.Empty;
            DraftStartsOn = null;
            DraftEndsOn = null;
            foreach (var s in StoreTargets) s.IsSelected = false;
            TargetsAllStores = true;

            await LoadListAsync();
        }
        catch (StoreScopeViolationException ex)
        {
            // Mağaza scope-u çatmır (məsələn öz filialından kənara elan). Səbəb açıq deyilir.
            StatusMessage = $"Bu filiala elan yaymaq səlahiyyətiniz yoxdur ({ex.Operation}).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ANNOUNCEMENT_BROADCAST_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Elan yayımlanmadı");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Geri çəkmə — sətir SİLİNMİR, yalnız yeni görüntülənmə dayanır.</summary>
    [RelayCommand]
    private async Task WithdrawAsync(AnnouncementRow? row)
    {
        if (row is null || IsDenied || !row.IsActive) return;

        try
        {
            IsBusy = true;
            var result = await _announcements.WithdrawAsync(
                _actor.CurrentStoreScope,
                _actor.CurrentScope.TenantId,
                row.Id,
                _actor.ActorId);

            StatusMessage = result.Outcome == AnnouncementOutcome.Ok
                ? $"«{row.Title}» geri çəkildi — sətir silinmədi, yalnız görüntülənmə dayandı."
                : DescribeOutcome(result.Outcome);

            if (result.Outcome == AnnouncementOutcome.Ok) await LoadListAsync();
        }
        catch (StoreScopeViolationException ex)
        {
            StatusMessage = $"Bu elanı geri çəkmək səlahiyyətiniz yoxdur ({ex.Operation}).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ANNOUNCEMENT_WITHDRAW_FAILED id={Id}", row.Id);
            StatusMessage = UserFacingError.Describe(ex, "Elan geri çəkilmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Use case nəticəsinin Azərbaycanca qarşılığı — enum adı istifadəçiyə çıxmır.</summary>
    internal static string DescribeOutcome(AnnouncementOutcome outcome) => outcome switch
    {
        AnnouncementOutcome.Ok => "Elan yayımlandı.",
        AnnouncementOutcome.UntrustedClock =>
            "Server vaxtı təsdiqlənmədiyi üçün elan yayımlanmadı — vaxt mənbəyini yoxlayın.",
        AnnouncementOutcome.NotFound => "Elan tapılmadı (başqa sessiyada dəyişdirilmiş ola bilər).",
        AnnouncementOutcome.InvalidInput =>
            $"Başlıq ən azı {Announcement.MinTitleLength}, mətn ən azı {Announcement.MinMessageLength} " +
            "simvol olmalıdır; hədəf filial seçimi əhatə ilə uyğun gəlməlidir.",
        AnnouncementOutcome.InvalidState => "Bu elan artıq geri çəkilib.",
        AnnouncementOutcome.DateRangeNotSupported => MigrationMissingNotice,
        _ => outcome.ToString(),
    };

    private static DateOnly? ToDateOnly(DateTime? value) =>
        value is DateTime d ? DateOnly.FromDateTime(d) : null;
}

/// <summary>Hədəf filial seçicisi. <see cref="IsSelected"/> dəyişkəndir — checkbox bağlanır.</summary>
public partial class StoreTargetOption : ObservableObject
{
    public StoreTargetOption(Guid id, string name)
    {
        Id = id;
        Name = name;
    }

    public Guid Id { get; }
    public string Name { get; }

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Siyahı sətri — aqreqatın EKRAN forması (aqreqatın özü XAML-a bağlanmır).</summary>
public sealed class AnnouncementRow
{
    public AnnouncementRow(Announcement a, Func<Guid, string> storeNameOf)
    {
        Id = a.Id;
        Title = a.TitleAz;
        Message = a.Message;
        IsActive = a.IsActive;
        StatusLabel = a.IsActive ? "Aktiv" : "Geri çəkilib";
        // Geri çəkilmiş elan XƏTA deyil — neytral «Məlumat» nişanı verilir, qırmızı yox.
        StatusKind = a.IsActive
            ? Controls.HaulixShell.StatusKind.Aktiv
            : Controls.HaulixShell.StatusKind.Məlumat;
        CreatedLabel = a.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

        ScopeLabel = a.Scope == AnnouncementScope.All
            ? "Bütün filiallar"
            : string.Join(", ", a.TargetStoreIds.Select(storeNameOf));

        // Tarixsiz elan üçün sətir GÖSTƏRİLMİR (boş mətn) — «—» yazmaq aralığın olub
        // boş qaldığı təəssüratını verərdi.
        DateRangeLabel = (a.StartsOn, a.EndsOn) switch
        {
            (null, null) => string.Empty,
            ({ } s, null) => $"{Fmt(s)} tarixindən etibarən",
            (null, { } e) => $"{Fmt(e)} tarixinə qədər",
            ({ } s, { } e) when s == e => Fmt(s),
            ({ } s, { } e) => $"{Fmt(s)} — {Fmt(e)}",
        };
        HasDateRange = DateRangeLabel.Length > 0;
    }

    public Guid Id { get; }
    public string Title { get; }
    public string Message { get; }
    public bool IsActive { get; }
    public string StatusLabel { get; }
    public Controls.HaulixShell.StatusKind StatusKind { get; }
    public string CreatedLabel { get; }
    public string ScopeLabel { get; }
    public string DateRangeLabel { get; }
    public bool HasDateRange { get; }

    private static string Fmt(DateOnly d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
}
