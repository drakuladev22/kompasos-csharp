using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Fines;

/// <summary>
/// FAZA 6 / Y-31 (UI yarısı) — Kamera Operatorunun MANUAL cərimə ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="FineIssuanceUseCase.IssueManualAsync"/> tam yazılmışdı
/// (idempotentlik, mağaza sərhədi, etibarlı vaxt, bu sessiyada əlavə edilmiş runtime icazə
/// qapısı), lakin PRODUKSİYADA HEÇ BİR ÇAĞIRANI yox idi. Yəni operatorun gördüyü pozuntunu
/// sistemə salmaq üçün yol MÖVCUD DEYİLDİ — cərimə yalnız avtomatik (gecikmə) yolla yaranırdı.
/// </para>
///
/// <para>
/// <b>FOTO SÜBUTU MƏCBURİDİR</b> və o, birbaşa Drive-a YÜKLƏNMİR: fayl lokal yükləmə
/// növbəsinə (<see cref="IEvidenceUploadQueue"/>) qoyulur və növbənin qaytardığı açar
/// cəriməyə <c>photo_evidence_url</c> kimi yazılır. Səbəb: kiosk şəbəkəsi qopuq ola bilər,
/// operator isə pozuntunu HƏMİN AN qeyd etməlidir. Baytlar sonra arxa fonda gedir; «Drive-da
/// varmı» sualına isə ayrıca port (<c>IFineEvidenceSyncReader</c>) cavab verir və cərimə
/// sübutsuz DƏRC EDİLMİR (Y-30).
/// </para>
///
/// <para>
/// <b>Ekran «görmək = səlahiyyət» qaydasına tabedir:</b> marşrut
/// <c>can_issue_fines</c> arxasındadır və use case həmin flag-i RUNTIME-də yenidən yoxlayır
/// (fərdi DENY override-ı menyudan sonra da tətbiq olunsun).
/// </para>
/// </summary>
public partial class ManualFineIssueViewModel : ObservableObject
{
    private readonly FineIssuanceUseCase _fines;
    private readonly IEmployeeDirectory _employees;
    private readonly CatalogManagementUseCase _catalog;
    private readonly IDriveScopeFactory _driveScopes;
    private readonly IServerClock _clock;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ManualFineIssueViewModel> _log;

    public ObservableCollection<EmployeeSummary> Employees { get; } = new();
    public ObservableCollection<FineTypeCatalogItem> FineTypes { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private EmployeeSummary? _selectedEmployee;
    [ObservableProperty] private FineTypeCatalogItem? _selectedFineType;
    [ObservableProperty] private string _amountText = string.Empty;

    /// <summary>Seçilmiş foto faylının yolu — yalnız göndərişə qədər yaddaşda.</summary>
    [ObservableProperty] private string? _evidenceFilePath;

    /// <summary>
    /// GÖNDƏRİŞ AÇARI — D7 ikiqat-göndəriş zəmanətinin GUI yarısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> açar göndərmə anında <c>Guid.NewGuid()</c> ilə yaradılırdı, yəni
    /// HƏR klik yeni açarla gəlirdi və <c>FindByIdempotencyKeyAsync</c> heç vaxt uyğunluq
    /// tapa bilmirdi. Aqreqatın müqaviləsi (<c>Fine.IdempotencyKey</c>) bunun ƏKSİNİ deyir:
    /// açar «GUI FORMA AÇILANDA bir dəfə yaradılır». Şəbəkə taymautu / yenidən cəhd
    /// ikinci cərimə yazırdı — yəni zəmanət faktiki olaraq ölü idi. <c>IsBusy</c> yalnız
    /// EYNİ prosesdəki ikiqat kliki tutur, təkrar cəhdi yox.
    /// </para>
    /// <para>
    /// <b>Niyə məzmun dəyişəndə YENİLƏNİR:</b> əks halda operator xətadan sonra məbləği
    /// və ya işçini düzəldib göndərsə, köhnə açar <c>FindByIdempotencyKeyAsync</c> ilə
    /// ƏVVƏLKİ cəriməni qaytarardı və ekran «yazıldı» deyərdi — düzəliş isə heç vaxt
    /// DB-yə getməzdi. Açar məhz sətrin MƏZMUNUNA bağlıdır.
    /// </para>
    /// </summary>
    private Guid _submissionKey = Guid.NewGuid();

    /// <summary>Forma məzmunu göndərişdən sonra dəyişdi — növbəti göndəriş YENİ sətirdir.</summary>
    private void InvalidateSubmissionKey() => _submissionKey = Guid.NewGuid();

    public string EvidenceFileName =>
        string.IsNullOrEmpty(EvidenceFilePath) ? "Foto seçilməyib" : Path.GetFileName(EvidenceFilePath);

    /// <summary>
    /// Test seam — prodda fayl seçimi dialoqu açır. WPF dialoqu pəncərəsiz mühitdə
    /// işləmir, ona görə YALNIZ dialoq nöqtəsi əvəzlənir (eyni naxış
    /// <c>KioskViewModel.ShowReasonPrompt</c>-dadır).
    /// </summary>
    public Func<string?> PickEvidenceFile { get; set; } = DefaultPickEvidenceFile;

    public ManualFineIssueViewModel(
        FineIssuanceUseCase fines,
        IEmployeeDirectory employees,
        CatalogManagementUseCase catalog,
        IDriveScopeFactory driveScopes,
        IServerClock clock,
        ICurrentActorContext actor,
        ILogger<ManualFineIssueViewModel> log)
    {
        _fines = fines ?? throw new ArgumentNullException(nameof(fines));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _driveScopes = driveScopes ?? throw new ArgumentNullException(nameof(driveScopes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Cərimə yazmaq üçün hazırdırmı — XAML düyməni buna bağlayır.</summary>
    public bool CanIssue =>
        !IsBusy
        && SelectedEmployee is not null
        && SelectedFineType is not null
        && !string.IsNullOrWhiteSpace(EvidenceFilePath)
        && TryParseAmount(out _);

    partial void OnSelectedEmployeeChanged(EmployeeSummary? value)
    {
        InvalidateSubmissionKey();
        OnPropertyChanged(nameof(CanIssue));
    }
    /// <summary>
    /// Növ seçiləndə məbləğ KATALOQDAN doldurulur — operator onu yaza bilmir.
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI (anti-fraud):</b> `AmountText` sərbəst redaktə olunan giriş idi və
    /// use case onu kataloqla TUTUŞDURMURDU. Yəni kataloqda 5 AZN olan pozuntuya görə
    /// 500 AZN kəsmək, tanışına isə 0.01 AZN yazmaq mümkün idi — audit sətri tamamilə
    /// normal görünürdü. İndi qapı İKİ yerdədir: burada dəyər yalnız GÖSTƏRİLİR
    /// (XAML-də salt-oxunan), use case tərəfində isə uyğunsuzluq açıq istisna atır
    /// (CLAUDE.md §5 «hər qayda İKİ yerdə»).
    /// </para>
    /// </summary>
    partial void OnSelectedFineTypeChanged(FineTypeCatalogItem? value)
    {
        // Deaktiv növ `AmountForNewFine()`-də istisna atır; burada isə sadəcə boş göstərilir —
        // seçim siyahısı onsuz da yalnız aktiv növləri gətirir, bu, ikinci qatdır.
        AmountText = value is { IsActive: true }
            ? value.StandardAmount.Amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;

        OnPropertyChanged(nameof(CanIssue));
    }
    partial void OnAmountTextChanged(string value)
    {
        InvalidateSubmissionKey();
        OnPropertyChanged(nameof(CanIssue));
    }
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanIssue));

    partial void OnEvidenceFilePathChanged(string? value)
    {
        OnPropertyChanged(nameof(EvidenceFileName));
        OnPropertyChanged(nameof(CanIssue));
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = null;
        try
        {
            var scope = _actor.ActingScope;
            var storeId = SingleStoreOrNull();

            // Kamera Operatoru STRUKTURAL olaraq TƏK mağazadadır — siyahı da həmin
            // mağaza ilə məhdudlaşır. Bütün şəbəkənin işçilərini göstərmək operatorun
            // görmədiyi adama cərimə yazmasına imkan verərdi.
            var list = storeId is Guid sid
                ? await _employees.ListActiveByStoreAsync(scope, sid).ConfigureAwait(true)
                : Array.Empty<EmployeeSummary>();

            // Görmək = səlahiyyət: operator özünü və özündən aşağı OLMAYAN pillələri (HR,
            // digər nəzarətçilər) siyahıda görmür — domen onlara cəriməni onsuz da rədd edir
            // (FineIssuanceUseCase: self + strict hierarchy). Canlı QA-da nəzarətçi özünə
            // cərimə yaza bilmişdi (2026-09-26).
            Employees.Clear();
            foreach (var e in list)
                if (e.Id != _actor.ActorId && RoleGuard.CanActOn(_actor.ActorRole, e.Role))
                    Employees.Add(e);

            var types = await _catalog.ListFineTypesForSelectionAsync(scope.TenantId).ConfigureAwait(true);
            FineTypes.Clear();
            foreach (var t in types) FineTypes.Add(t);

            if (storeId is null)
                StatusMessage = "Mağaza müəyyən edilmədi — cərimə yazmaq üçün kiosk mağazası lazımdır.";
            else if (Employees.Count == 0)
                StatusMessage = "Bu mağazada aktiv işçi tapılmadı.";
            else if (FineTypes.Count == 0)
                // BOŞ KATALOQ SÜKUTLA BURAXILMIR (QA ssenarisində tapıldı, 2026-09-21).
                //
                // `fine_types` yeni şirkətdə SEED OLUNMUR — yəni hər təzə quraşdırmada bu
                // siyahı boşdur. Əvvəl ekran normal açılırdı: açılan siyahı boş, «İcra et»
                // sönük, səbəb heç yerdə yazılmırdı. Operator nə səhv etdiyini tapa
                // bilmirdi, çünki səhv onda DEYİLDİ.
                //
                // Avtomatik cərimələr (gecikmə, icazədən gec qayıtma) növ tələb etmir və
                // işləməyə davam edir — bloklanan yalnız MANUAL cərimədir; mesaj da məhz
                // bunu deyir.
                StatusMessage =
                    "Cərimə növü kataloqu boşdur — manual cərimə yazıla bilməz. "
                    + "«Kataloqlar» ekranından ən azı bir cərimə növü əlavə edilməlidir "
                    + "(bu, CEO səlahiyyətidir). Avtomatik cərimələr bundan asılı deyil.";
        }
        catch (Exception ex)
        {
            // Boş siyahı SÜKUTLA göstərilmir: «işçi yoxdur» ilə «oxuya bilmədik» fərqli
            // hallardır və ikincisi görünməsə operator səbəbsiz gözləyərdi.
            _log.LogError(ex, "MANUAL_FINE_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Siyahılar yüklənmədi");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectEvidence()
    {
        var path = PickEvidenceFile();
        if (!string.IsNullOrWhiteSpace(path)) EvidenceFilePath = path;
    }

    [RelayCommand]
    private async Task IssueAsync()
    {
        if (!CanIssue) return;
        if (SelectedEmployee is null || SelectedFineType is null) return;
        if (!TryParseAmount(out var amount)) return;
        if (SingleStoreOrNull() is not Guid storeId) return;

        IsBusy = true;
        StatusMessage = null;
        try
        {
            var (now, _) = await _clock.NowAsync().ConfigureAwait(true);
            var scope = _actor.ActingScope;

            // 1) Foto ƏVVƏLCƏ növbəyə. Cərimə sətri sübut açarı OLMADAN yaradılmamalıdır —
            //    əks halda sübutsuz pul kəsintisi yaranardı.
            var bytes = await File.ReadAllBytesAsync(EvidenceFilePath!).ConfigureAwait(true);
            var drive = _driveScopes.Create(scope, scope.TenantId);
            // Sübut növbəsi də TƏKRAR-TƏHLÜKƏSİZ olmalıdır: `Guid.NewGuid()` hər cəhddə
            // yeni yükləmə sətri yaradırdı, yəni bir cərimə üçün eyni foto dəfələrlə
            // Drive-a gedirdi. Sahib açarı göndəriş açarından törəyir.
            var evidenceKey = await drive.Queue.EnqueueAsync(
                scope.TenantId, UploadOwnerType.Fine, ownerId: _submissionKey.ToString("N"),
                storeId: storeId, fileName: Path.GetFileName(EvidenceFilePath!),
                content: bytes, takenAtUtc: now, nowUtc: now).ConfigureAwait(true);

            // 2) Cərimə. Açar FORMA SƏVİYYƏSİNDƏDİR (`_submissionKey`) — bax həmin sahənin
            //    şərhinə: eyni məzmunun təkrar göndərilməsi eyni açarla gəlir və use case
            //    mövcud cəriməni qaytarır; məzmun dəyişəndə isə açar yenilənir.
            var fine = await _fines.IssueManualAsync(
                _actor.CurrentStoreScope, scope.TenantId, SelectedEmployee.Id, storeId,
                _actor.ActorId, SelectedFineType.Id, new Money(amount),
                photoEvidenceUrl: evidenceKey,
                idempotencyKey: _submissionKey).ConfigureAwait(true);

            // Nəticə İNSAN dilində: əvvəl «№ c13652b6…» xam ID göstərilirdi — operator kimə nə
            // yazdığını mətndən oxuya bilmirdi (canlı QA, 2026-09-26). «İcmala düşdü» də
            // deyilir: işçi cəriməni yalnız nəşrdən sonra görür, operator bunu bilməlidir.
            StatusMessage = $"Cərimə yazıldı: {SelectedEmployee.FullName} — {fine.Amount} " +
                            $"(«{SelectedFineType.Name}»). İcmala düşdü; nəşr olunanda işçi görəcək. " +
                            "Foto yükləmə növbəsindədir.";
            ResetForm();
        }
        catch (UnauthorizedFineIssuanceException ex)
        {
            // Y-31 runtime qapısı — səbəb istifadəçiyə OLDUĞU KİMİ göstərilir.
            StatusMessage = ex.Message;
        }
        catch (EvidenceValidationException ex)
        {
            // Yararsız fayl növbəyə DÜŞMÜR — səbəb dərhal ekranda.
            StatusMessage = $"Foto qəbul edilmədi: {ex.Message}";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MANUAL_FINE_ISSUE_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Cərimə yazılmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Forma TAM təmizlənir — növ də daxil.
    /// <para>
    /// Əvvəl növ seçili qalır, məbləğ isə boşaldılırdı. Məbləğ yalnız növ DƏYİŞƏNDƏ
    /// kataloqdan dolur, eyni növü yenidən seçmək isə dəyişiklik sayılmır — nəticədə düymə
    /// səbəbsiz sönük qalırdı və operator ekrandan çıxıb qayıtmalı olurdu (canlı QA, F12).
    /// </para>
    /// </summary>
    private void ResetForm()
    {
        SelectedEmployee = null;
        SelectedFineType = null;
        AmountText = string.Empty;
        EvidenceFilePath = null;

        // Növbəti cərimə YENİ sətirdir. `OnSelectedEmployeeChanged` onsuz da açarı
        // yeniləyir, lakin buradakı açıq çağırış sıradan asılı olmamağı təmin edir.
        InvalidateSubmissionKey();
    }

    /// <summary>Test görünüşü — göndərişdə istifadə olunan açar.</summary>
    internal Guid SubmissionKey => _submissionKey;

    /// <summary>
    /// Operatorun mağazası. <see cref="StoreScope"/> TƏK mağaza daşımırsa <c>null</c> —
    /// «hansı mağaza?» sualı təxminlə cavablanmamalıdır (cərimə mağazaya bağlanır).
    /// </summary>
    private Guid? SingleStoreOrNull()
    {
        var stores = _actor.CurrentStoreScope.StoreIds;
        return stores is { Count: 1 } ? System.Linq.Enumerable.Single(stores) : null;
    }

    /// <summary>
    /// Məbləğ. <b>Mənfi və sıfır QƏBUL EDİLMİR</b> — sıfır cərimə audit sətrini mənasız,
    /// mənfi isə ödəniş edərdi.
    /// </summary>
    internal bool TryParseAmount(out decimal amount)
    {
        amount = 0m;
        var raw = (AmountText ?? string.Empty).Trim().Replace(',', '.');
        if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out amount))
            return false;
        return amount > 0m;
    }

    private static string? DefaultPickEvidenceFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Foto sübutu seçin",
            Filter = "Şəkil (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
