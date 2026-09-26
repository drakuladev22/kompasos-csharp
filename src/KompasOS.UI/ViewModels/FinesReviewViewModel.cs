using KompasOS.Core.Domain.Policies;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// Gözləyən cərimə icmalı (PENDING_REVIEW) — yalnız <c>can_publish_fines</c> icazəsi olan
/// (Root/CEO/Admin/HR Admin) görür; kamera-tipli rol HEÇ VAXT bu flag-i daşımır (hardlock,
/// bax <see cref="PermissionCatalog.IsCameraOnly"/>) — sidebar-da bu ekran onlara görünmür.
/// Təsdiq/rədd <see cref="FineReviewUseCase"/>-ə həvalə olunur (icazə+audit domen tərəfindədir).
/// <para>
/// <b>Filial sahəsi = aktorun <see cref="StoreScope"/>-u</b> (2026-09-26). Əvvəl
/// «müvəqqəti debug» <c>ScopeStoreId = Guid.Empty</c> vardı və heç vaxt doldurulmurdu —
/// gözləyən cərimə siyahısı HƏMİŞƏ boş idi, kameranın yazdığı cərimə nəşr oluna bilmirdi
/// (canlı QA: iki cərimə yazıldı, icmal «yoxdur» dedi).
/// </para>
/// <para>
/// <b>EKRAN İKİ NÖVBƏ SAXLAYIR — ONLAR EYNİ ŞEY DEYİL:</b>
/// <list type="number">
/// <item><b>Gözləyən cərimələr</b> (<see cref="PendingFines"/>) — hələ NƏŞR OLUNMAMIŞ
/// (<c>PENDING_REVIEW</c>) sətirlər. Bunların etiraz pəncərəsi hələ AÇILMAYIB, ona görə
/// burada «etiraz» anlayışı yoxdur. Qapı: <see cref="Permission.CanPublishFines"/>.</item>
/// <item><b>K-18 — İşçi etirazları</b> (<see cref="Appeals"/>) — NƏŞR OLUNMUŞ cəriməyə
/// qarşı işçinin 72 saat ərzində göndərdiyi etirazlar. Qapı AYRIDIR:
/// <see cref="Permission.CanApproveLeaveAppeal"/>. Route policy onsuz da hər iki flag-i
/// qəbul edir, yəni yalnız etirazlara baxan HR_Admin bu ekranı açır və YALNIZ etiraz
/// bölməsini görür.</item>
/// </list>
/// </para>
/// <para>
/// <b>K-18 niyə buraya əlavə olundu:</b> <c>FineAppeal</c> aqreqatı, <c>MarkAppealOpened</c>
/// və <c>IsExportable</c>-in dördüncü şərti domendə hazır idi, lakin etiraza baxan EKRAN
/// yox idi — işçinin etirazı heç yerə düşmürdü və cərimə 72-ci saatda avtomatik ixraca
/// gedirdi.
/// </para>
/// </summary>
public partial class FinesReviewViewModel : ObservableObject
{
    private readonly IFineRepository _fines;
    private readonly IEmployeeDirectory _employees;
    private readonly FineReviewUseCase _review;
    private readonly FineAppealUseCase _appeals;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FinesReviewViewModel> _log;
    private readonly IStoreRepository? _stores;

    public ObservableCollection<FineRowViewModel> PendingFines { get; } = new();

    /// <summary>K-18 — qərar gözləyən işçi etirazları (PENDING + EXPIRED).</summary>
    public ObservableCollection<FineAppealRowViewModel> Appeals { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Etiraz bölməsinin qapısı — «görmək = səlahiyyət». Flag yoxdursa
    /// <see cref="Appeals"/> ÜMUMİYYƏTLƏ doldurulmur (boş kolleksiya = render olunacaq sətir yoxdur).</summary>
    public bool CanReviewAppeals => _actor.HasPermission(Permission.CanApproveLeaveAppeal);

    /// <summary>Cərimə icmalı bölməsinin qapısı — etiraz bölməsindən AYRI səlahiyyət.</summary>
    public bool CanReviewFines => _actor.HasPermission(Permission.CanPublishFines);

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

    private readonly ISystemLimits? _limits;

    /// <summary>
    /// «Etiraz gecikib» həddi (#56). Root parametri <c>FINE_APPEAL_WINDOW_HOURS</c>-dur və
    /// HƏQİQƏTƏN oxunan açardır — lakin bu ekran onu nəzərə almır, aqreqatın 72 saatlıq
    /// fallback-ına düşürdü. Nəticədə Root pəncərəni 168 saata qaldırsa da, HR siyahısında
    /// etirazlar 72-ci saatda «gecikib» görünürdü.
    /// </summary>
    private int _appealSlaHours = FineAppeal.MinAppealSlaHours;

    public FinesReviewViewModel(
        IFineRepository fines,
        IEmployeeDirectory employees,
        FineReviewUseCase review,
        FineAppealUseCase appeals,
        ICurrentActorContext actor,
        ILogger<FinesReviewViewModel> log,
        ISystemLimits? limits = null,
        IStoreRepository? stores = null)
    {
        _stores = stores;
        _fines = fines;
        _employees = employees;
        _review = review;
        _appeals = appeals;
        _actor = actor;
        _log = log;
        _limits = limits;
    }

    /// <summary>SLA-nı limitlərdən oxuyur; oxunmasa aqreqat fallback-ı qalır.</summary>
    private async Task RefreshAppealSlaAsync(CancellationToken ct = default)
    {
        if (_limits is null) return;
        try
        {
            var hours = await _limits
                .GetIntAsync(_actor.CurrentScope, SystemLimitKey.FineAppealWindowHours, ct)
                .ConfigureAwait(true);
            if (hours > 0) _appealSlaHours = hours;
        }
        catch (Exception ex)
        {
            // Limit oxunmadısa siyahı YENƏ göstərilir — fallback ilə.
            _log.LogDebug(ex, "FINE_APPEAL_SLA_FALLBACK");
        }
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Gözləyən cərimələr yüklənir…";

            var employeesById = (await _employees.ListActiveAsync(_actor.CurrentScope))
                .ToDictionary(e => e.Id, e => e.FullName);

            PendingFines.Clear();
            var fineNote = CanReviewFines ? await LoadPendingFinesAsync(employeesById) : string.Empty;

            var appealNote = await LoadAppealsAsync(employeesById);

            StatusMessage = string.Join("  ", new[] { fineNote, appealNote }
                .Where(s => !string.IsNullOrEmpty(s)));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Gözləyən cərimə siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Nəşr gözləyən cərimələr — aktorun bütün filial sahəsi üzrə. AYRICA try/catch-lidir:
    /// cərimə sorğusu sınsa da etiraz növbəsi yüklənməlidir (işçinin etirazı gözləyir), səbəb
    /// isə ekranda görünür.
    /// </summary>
    private async Task<string> LoadPendingFinesAsync(System.Collections.Generic.Dictionary<Guid, string> employeesById)
    {
        try
        {
            var storeNames = await StoreNamesAsync();
            var list = await _fines.ListPendingReviewInScopeAsync(_actor.CurrentStoreScope);
            foreach (var f in list.OrderBy(f => f.IssuedAt))
            {
                var name = employeesById.TryGetValue(f.EmployeeId, out var n) ? n : "İşçi #" + f.EmployeeId.ToString()[..8];
                var store = storeNames.TryGetValue(f.StoreId, out var s) ? s : "Filial #" + f.StoreId.ToString()[..8];
                PendingFines.Add(new FineRowViewModel(f, name, store));
            }

            // Boş halda boş sətir — «Gözləyən cərimə yoxdur» kartı onsuz da görünür.
            return list.Count > 0
                ? $"{list.Count} cərimə icmal gözləyir."
                : string.Empty;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Gözləyən cərimə siyahısı yüklənmədi");
            return UserFacingError.Describe(ex, "Gözləyən cərimələr yüklənmədi");
        }
    }

    /// <summary>Filial adları — icmal bütün filialları əhatə edir, sətirdə filial görünməlidir.
    /// Oxunmasa siyahı YENƏ göstərilir (qısa ID ilə).</summary>
    private async Task<System.Collections.Generic.Dictionary<Guid, string>> StoreNamesAsync()
    {
        if (_stores is null || _actor.CurrentScope.IsRoot) return new();
        try
        {
            var list = await _stores.ListAsync(_actor.CurrentScope, includeInactive: true);
            return list.ToDictionary(s => s.Id, s => s.Name);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "FINE_REVIEW_STORE_NAMES_FAILED");
            return new();
        }
    }

    /// <summary>
    /// K-18 — etiraz növbəsi. AYRICA try/catch-lidir: etiraz portu qoşulmayıbsa cərimə
    /// icmalı İŞLƏMƏYƏ DAVAM EDİR, səbəb isə ekranda görünür (sükutla udulmur).
    /// </summary>
    private async Task<string> LoadAppealsAsync(System.Collections.Generic.Dictionary<Guid, string> employeesById)
    {
        // #56 — SLA hər yükləmədə yenidən oxunur: Root pəncərəni dəyişən kimi
        // «gecikib» işarəsi də dərhal ona tabe olmalıdır.
        await RefreshAppealSlaAsync().ConfigureAwait(true);
        Appeals.Clear();

        // «Görmək = səlahiyyət»: flag yoxdursa növbə OXUNMUR da — icazəsiz aktor üçün
        // sətirlər ümumiyyətlə mövcud olmur.
        if (!CanReviewAppeals) return string.Empty;

        // Root (cross-tenant) sessiya: etiraz növbəsi BİR şirkətin sənədidir və
        // `TenantScope.Create(Root sentinel)` AÇIQ istisna atır. Əvvəl bu, ekranda izahsız
        // «Xəta: log-a baxın» kimi görünürdü — səbəbi jurnalda axtarmaq lazım gəlirdi.
        if (_actor.CurrentScope.IsRoot)
            return "Etiraz növbəsi bir şirkətin sənədidir — Root sessiyasında göstərilmir.";

        try
        {
            var list = await _appeals.ListUndecidedAsync(_actor.CurrentScope.TenantId, _actor.ActorId);
            foreach (var a in list)
            {
                // Cərimə ayrıca oxunur: etiraz sətrində məbləğ YOXDUR, HR isə «nə qədər pul
                // mübahisəlidir?» sualına cavab görməlidir.
                Fine? fine = null;
                try { fine = await _fines.GetByIdAsync(_actor.CurrentScope, a.FineId); }
                catch (Exception ex) { _log.LogWarning(ex, "Etirazın cəriməsi oxunmadı: {Fine}", a.FineId); }

                var name = employeesById.TryGetValue(a.EmployeeId, out var n) ? n : a.EmployeeId.ToString();
                Appeals.Add(new FineAppealRowViewModel(a, fine, name, _appealSlaHours));
            }

            return list.Count > 0
                ? $"{list.Count} işçi etirazı qərar gözləyir."
                : "Qərar gözləyən etiraz yoxdur.";
        }
        catch (NotSupportedException ex)
        {
            // Port implement edilməyib — BOŞ SİYAHI göstərmək olmaz: HR növbəni boş sanar,
            // işçinin etirazı isə cavabsız qalıb 72-ci saatda pul kəsintisinə çevrilər.
            _log.LogError(ex, "Etiraz növbəsi adapteri dəstəklənmir");
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Etiraz növbəsi yüklənmədi");
            return "Etiraz növbəsi yüklənmədi — log-a baxın.";
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>Düymə-səviyyəli əlavə mühafizə (defence-in-depth): sidebar naviqasiyası artıq
    /// can_publish_fines olmayanı bu ekrana buraxmır, amma əməliyyat düymələri özləri də
    /// eyni yoxlamanı təkrarlayır — SEC-001 kamera-tipli rolun heç vaxt bu flag-i
    /// daşımadığı üçün burada da bağlı qalır.
    /// <para>
    /// <b>Senior review #5 fix:</b> əvvəl birbaşa <c>PermissionCatalog.DefaultsByRole</c>
    /// oxunurdu — yəni YALNIZ rol-defoltu. Domen isə fərdi override-a üstünlük verir
    /// (bax <c>Employee.HasPermission</c>). Nəticədə icazəsi GERİ ALINMIŞ HrAdmin-də düymə
    /// AKTİV görünürdü və klikləyəndə izahsız <c>UnauthorizedAccessException</c> atılırdı.
    /// <see cref="ICurrentActorContext.HasPermission"/> grant/revoke override-larını
    /// nəzərə alır (deny hər zaman qazanır).
    /// </para></summary>
    private bool CanReview() => _actor.HasPermission(Permission.CanPublishFines);

    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task Approve(FineRowViewModel row)
    {
        var confirm = KompasDialog.Show(
            $"«{row.EmployeeName}» üçün {row.Amount} cərimə bütün filiallara göndərilsin (nəşr edilsin)?",
            "Cəriməni təsdiqlə",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            await _review.ApproveAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, row.Fine.Id);
            await LoadAsync();
            // Nəticə yükləmədən SONRA — əks halda LoadAsync onu sayla əvəz edərdi.
            StatusMessage = $"Cərimə nəşr olundu: {row.EmployeeName} — işçi artıq görür.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cərimə təsdiqi uğursuz oldu");
            KompasDialog.Show(UserFacingError.Describe(ex), "Təsdiq uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task Reject(FineRowViewModel row)
    {
        var reason = ReasonInputWindow.Prompt(
            "Cəriməni rədd et",
            $"«{row.EmployeeName}» üçün cərimənin icmalda ləğvi (heç vaxt nəşr olunmayacaq) səbəbi " +
            $"(minimum {Fine.MinReversalReasonLength} simvol):",
            Fine.MinReversalReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            await _review.RejectAsync(_actor.CurrentStoreScope, ScopeTenantId, _actor.ActorId, row.Fine.Id, reason);
            await LoadAsync();
            StatusMessage = $"Cərimə rədd edildi: {row.EmployeeName} — işçiyə görünməyəcək.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cərimə rəddi uğursuz oldu");
            KompasDialog.Show(UserFacingError.Describe(ex), "Rədd uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    // ══════════════════════ K-18 — İŞÇİ ETİRAZLARINA BAXIŞ ══════════════════════
    //
    // Qapı `CanApproveLeaveAppeal`-dir və cərimə icmalının `CanPublishFines` qapısından
    // AYRIDIR: icmal «cərimə ümumiyyətlə yazılsınmı?» sualıdır, etiraz isə artıq yazılmış
    // cəriməyə qarşı işçinin hüququdur. Səlahiyyət yoxlaması use case-də TƏKRARLANIR —
    // buradakı `CanExecute` yalnız düymənin görünüşünü idarə edir.

    private bool CanDecideAppeal() => CanReviewAppeals;

    /// <summary>
    /// Etirazı QƏBUL et — cərimə TAM ləğv və ya AZALDILIR. İki addım ayrıca soruşulur:
    /// «nə qədər» və «niyə». Tək dialoqda birləşdirsəydik, HR məbləği yazıb izahı boş
    /// buraxa bilərdi — halbuki izah işçiyə gedən yeganə cavabdır.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDecideAppeal))]
    private async Task ApproveAppeal(FineAppealRowViewModel row)
    {
        if (row is null) return;

        var mode = ChoiceInputWindow.Prompt(
            "Etirazı qəbul et",
            $"«{row.EmployeeName}» üçün {row.AmountText} məbləğində cəriməyə nə edilsin?",
            new[]
            {
                ("full", "Cəriməni TAM ləğv et (məbləğ 0 olur)"),
                ("reduce", "Məbləği azalt (yeni məbləğ soruşulacaq)"),
            },
            allowCancel: true);
        if (mode is null) return;

        Money? newAmount = null;
        if (mode == "reduce")
        {
            var raw = ReasonInputWindow.Prompt(
                "Yeni məbləğ",
                $"Azaldılmış məbləği daxil edin (orijinal: {row.AmountText}). " +
                "Məbləğ orijinaldan KİÇİK və müsbət olmalıdır:",
                minLength: 1,
                hint: "Yeni məbləğ",
                multiline: false);
            if (raw is null) return;

            if (!decimal.TryParse(raw.Replace(',', '.'),
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed <= 0m)
            {
                KompasDialog.Show(
                    "Məbləğ düzgün deyil — müsbət rəqəm gözlənilir (məs. 12.50).",
                    "Yanlış məbləğ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            newAmount = new Money(parsed);
        }

        var note = ReasonInputWindow.Prompt(
            "Qərar izahı",
            $"İşçiyə göndəriləcək izah (minimum {FineAppeal.MinDecisionNoteLength} simvol). " +
            "Bu mətn dəyişməz audit jurnalına düşür:",
            FineAppeal.MinDecisionNoteLength);
        if (note is null) return;

        await RunAppealDecisionAsync(async () =>
        {
            var result = await _appeals.ApproveAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, _actor.ActorId,
                row.AppealId, note, newAmount);

            StatusMessage = newAmount is Money m
                ? $"Etiraz qəbul olundu: «{row.EmployeeName}» — cərimə {m} məbləğinə azaldıldı."
                : $"Etiraz qəbul olundu: «{row.EmployeeName}» — cərimə tam ləğv edildi.";
            _ = result;
        }, "Etirazın qəbulu");
    }

    /// <summary>Etirazı RƏDD et — cərimə olduğu kimi qalır, izah MƏCBURİDİR.</summary>
    [RelayCommand(CanExecute = nameof(CanDecideAppeal))]
    private async Task RejectAppeal(FineAppealRowViewModel row)
    {
        if (row is null) return;

        var note = ReasonInputWindow.Prompt(
            "Etirazı rədd et",
            $"«{row.EmployeeName}» üçün rəddin səbəbi (minimum {FineAppeal.MinDecisionNoteLength} simvol). " +
            "İşçi nəyə görə rədd edildiyini bilməlidir:",
            FineAppeal.MinDecisionNoteLength);
        if (note is null) return;

        await RunAppealDecisionAsync(async () =>
        {
            await _appeals.RejectAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, _actor.ActorId,
                row.AppealId, note);
            StatusMessage = $"Etiraz rədd edildi: «{row.EmployeeName}» — cərimə qüvvədə qaldı.";
        }, "Etirazın rəddi");
    }

    /// <summary>
    /// Ortaq icra qabığı. Domen/use case istisnalarının mətni OLDUĞU KİMİ göstərilir —
    /// onlar istifadəçi üçün yazılmış izahlardır («işçi öz etirazına özü qərar verə bilməz»
    /// kimi), generik «xəta» ilə əvəz edilsə HR nə etməli olduğunu bilməzdi.
    /// </summary>
    private async Task RunAppealDecisionAsync(Func<Task> action, string label)
    {
        try
        {
            IsBusy = true;
            await action();
            await LoadAsync();
        }
        catch (UnauthorizedAccessException ex)
        {
            KompasDialog.Show(ex.Message, label, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Label} uğursuz oldu", label);
            KompasDialog.Show(UserFacingError.Describe(ex), $"{label} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }
}

/// <summary>
/// K-18 — bir etiraz sətrinin göstərim modeli. Yalnız GÖSTƏRMƏ: heç bir qərar, heç bir
/// hesablama. <paramref name="fine"/> <c>null</c> ola bilər (cərimə oxunmadı) — belədə
/// məbləğ «—» görünür, LAKİN sətir GİZLƏNMİR: cavabsız etiraz gizlədilməməlidir.
/// </summary>
public sealed class FineAppealRowViewModel
{
    /// <param name="slaHours">
    /// «Gecikib» həddi — Root parametrindən (<c>FINE_APPEAL_WINDOW_HOURS</c>) gəlir.
    /// Əvvəl ötürülmürdü və aqreqatın 72 saatlıq fallback-ı işləyirdi (#56).
    /// </param>
    public FineAppealRowViewModel(
        FineAppeal appeal, Fine? fine, string employeeName,
        int slaHours = FineAppeal.MinAppealSlaHours)
    {
        _appeal = appeal;
        _fine = fine;
        _slaHours = slaHours > 0 ? slaHours : FineAppeal.MinAppealSlaHours;
        EmployeeName = employeeName;
    }

    private readonly int _slaHours;

    private readonly FineAppeal _appeal;
    private readonly Fine? _fine;

    public Guid AppealId => _appeal.Id;
    public Guid FineId => _appeal.FineId;
    public string EmployeeName { get; }
    public string Reason => _appeal.Reason;
    public DateTimeOffset CreatedAt => _appeal.CreatedAt;
    public string CreatedText => _appeal.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

    /// <summary>Mübahisəli məbləğ — HR-ın ilk baxdığı rəqəm.</summary>
    public string AmountText => _fine is null ? "—" : _fine.Amount.ToString();

    public string SourceText => _fine?.Source switch
    {
        FineSource.AutoDelay => "İcazədən gecikmə",
        FineSource.AutoLateArrival => "İşə gecikmə",
        FineSource.ManualCamera => "Kamera qeydi",
        null => "Cərimə oxunmadı",
        _ => _fine.Source.ToString(),
    };

    /// <summary>SLA — neçə saatdır cavab gözləyir. <see cref="AppealStatus.Expired"/> də
    /// «gecikmiş» sayılır (M-6): müddətin bitməsi qərar deyil.</summary>
    public string WaitingText => $"{_appeal.AgeHours(DateTimeOffset.UtcNow):F0} saat";

    public bool IsOverdue => _appeal.IsOverdue(DateTimeOffset.UtcNow, _slaHours);

    public string StatusAz => _appeal.Status switch
    {
        AppealStatus.Pending => "Cavab gözləyir",
        AppealStatus.Expired => "Müddəti keçib — hələ qərar verilə bilər",
        AppealStatus.Approved => "Qəbul olunub",
        AppealStatus.Rejected => "Rədd olunub",
        _ => _appeal.Status.ToString(),
    };

    /// <summary>İşçinin əlavə etdiyi sənəd VARMI (UX-4).</summary>
    public bool HasDocument => _appeal.HasDocument;
}

/// <summary>Bir gözləyən cərimə sətrinin göstərim modeli.</summary>
public sealed class FineRowViewModel
{
    public FineRowViewModel(Fine fine, string employeeName, string storeName = "")
    {
        Fine = fine;
        EmployeeName = employeeName;
        StoreName = storeName;
    }

    public Fine Fine { get; }
    public string EmployeeName { get; }
    public string StoreName { get; }

    /// <summary>Cərimə növü kataloqu (FineTypeId → ad) Core-da hələ yoxdur — mənbə göstərilir.</summary>
    public string SourceDescription => Fine.Source == FineSource.ManualCamera
        ? "Kamera (manual)"
        : "Avtomatik gecikmə";

    public string Amount => Fine.Amount.ToString();
    public DateTimeOffset IssuedAt => Fine.IssuedAt;
    public string Status => Fine.Status switch
    {
        FineStatus.PendingReview => "İcmal gözləyir",
        FineStatus.Published => "Nəşr olunub",
        FineStatus.Reversed => "Ləğv edilib",
        FineStatus.Reduced => "Azaldılıb",
        _ => Fine.Status.ToString(),
    };
}
