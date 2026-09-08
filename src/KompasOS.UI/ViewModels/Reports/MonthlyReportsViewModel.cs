using KompasOS.Core.Domain.ValueObjects;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Reports;

/// <summary>
/// SPEC bölmə 6 — «Aylıq Hesabatlar» ekranı: <see cref="ReportingUseCase"/>-in İSTİFADƏÇİ QAPISI.
/// Bu ekrandan əvvəl use case DI-da mövcud idi, lakin heç bir UI onu çağırmırdı — Excel ixracı
/// istifadəçi üçün əlçatmaz idi.
///
/// <para>
/// <b>«HƏR İKİSİNİ BİR YERDƏ» DÜYMƏSİ QƏSDƏN YOXDUR:</b> bölmə 6 iki faylın
/// («Davamiyyət» və «Premiya və Cərimə») ayrı məqsədə xidmət etdiyini və QARIŞDIRILMAMALI
/// olduğunu tələb edir — səbəb <see cref="IMonthlyReportWriter"/> başlığında yazılıb: birləşmiş
/// fayl mühasibə cərimə sütununu maaş cədvəlinin yanında göstərərdi. Ekranda ona görə İKİ ayrı
/// düymə var və onları bir kliklə birləşdirən üçüncü düymə əlavə edilməməlidir.
/// </para>
///
/// <para>
/// <b>HESABLAMA BURADA DEYİL:</b> hansı cərimənin fayla düşməsi (4 şərtli export kilidi),
/// sahibkar payı bölgüsü və üst-üstə düşən dövr sayğacı <see cref="ReportingUseCase"/> və
/// <see cref="KompasOS.Core.Domain.Fines.Fine.IsExportable"/>-dədir. VM yalnız nəticəni göstərir.
/// </para>
///
/// <para>
/// <b>Qapı — <see cref="Permission.CanExportReports"/>:</b> naviqasiya elementi və route
/// bu flag arxasındadır (görmək = səlahiyyət). Burada təkrar yoxlama
/// <see cref="ICurrentActorContext.HasPermission"/> ilədir — rol-defoltu yox, çünki fərdi
/// grant/revoke yalnız orada nəzərə alınır (bax <c>FineManagementViewModel.CanPublish</c>).
/// </para>
/// </summary>
public partial class MonthlyReportsViewModel : ObservableObject
{
    /// <summary>Dövr seçicisində göstərilən il sayı (cari il + əvvəlki 5).</summary>
    public const int YearChoiceCount = 6;

    private readonly ReportingUseCase _reporting;
    private readonly IMonthlyReportFactsProvider _facts;
    private readonly IMonthlyReportWriter _writer;
    private readonly IFineRepository _fineRepository;
    /// <summary>
    /// Mağaza siyahısı — <b>BRENDİ DƏ</b> gətirən port. Əvvəl bunun üçün
    /// <c>IBenchmarkMetricProvider.ActiveStoresAsync</c> (yalnız <c>id → ad</c>) işlədilirdi;
    /// brend filtri üçün o kifayət etmir, çünki brend həmin lüğətdə heç görünmür.
    /// Ayrıca «store directory» portu QƏSDƏN yaradılmadı — eyni cədvələ iki oxu yolu
    /// biri dəyişəndə digərini sükutla köhnəldərdi.
    /// </summary>
    private readonly IStoreRepository _stores;

    private readonly ICurrentActorContext _actor;
    private readonly IDriveScopeFactory _driveScopes;
    private readonly IAmbientTenantContext _ambientTenant;
    private readonly IReportRecipientDirectory _recipients;
    private readonly ILogger<MonthlyReportsViewModel> _log;

    /// <summary>
    /// Diskə UĞURLA yazılmış son «Premiya və Cərimə» faylı — Drive-a məhz BU baytlar gedir.
    /// <para>
    /// <b>Niyə Drive düyməsi hesabatı YENİDƏN QURMUR:</b> disk ixracı cərimələri «ixrac olundu»
    /// işarələyir (<see cref="ReportingUseCase.MarkExportedAsync"/>), yəni ikinci qurulmada həmin
    /// cərimələr <see cref="KompasOS.Core.Domain.Fines.Fine.IsExportable"/> süzgəcindən keçmir və
    /// Drive-a CƏRİMƏSİZ, boş hesabat gedərdi. Baytları saxlamaqla «diskdəki fayl ilə göndərilən
    /// fayl EYNİDİR» zəmanəti də alınır — məhz bunun üçün <see cref="IMonthlyReportWriter"/>
    /// <c>byte[]</c> qaytarır (bax onun başlığı).
    /// </para>
    /// </summary>
    private PreparedReport? _lastBonusPenaltyFile;

    /// <summary>
    /// Diskə yazılmış hesabatın Drive-a göndərilməyə hazır surəti.
    /// <para>
    /// <b><c>StoreIds</c> saxlanılır, <c>Guid? StoreId</c> yox:</b> Drive paylaşımının alıcı
    /// dəsti faylın İÇİNDƏKİ mağaza dəsti ilə eyni olmalıdır. Brend hesabatı tək id-yə
    /// sığmadığı üçün burada siyahı gəzdirilir — əks halda brend faylı «null = hamısı»-ya
    /// düşüb şirkətin BÜTÜN işçiləri ilə paylaşılardı.
    /// </para>
    /// </summary>
    private readonly record struct PreparedReport(
        TenantScope Scope, ReportRange Range, string FileName, byte[] Content, IReadOnlyList<Guid>? StoreIds);

    /// <summary>
    /// Mağaza filtri: «Bütün mağazalar» (yalnız AllStores scope-da) → BRENDLƏR → tək mağazalar.
    /// </summary>
    public ObservableCollection<StoreChoice> StoreChoices { get; } = new();

    public IReadOnlyList<MonthChoice> MonthChoices { get; }
    public IReadOnlyList<int> YearChoices { get; }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    // ─────────────── dövr seçimi ───────────────

    [ObservableProperty] private bool _useFullMonth = true;
    [ObservableProperty] private bool _isCustomRange;
    [ObservableProperty] private int _selectedYear;
    [ObservableProperty] private MonthChoice _selectedMonth;
    [ObservableProperty] private DateTime? _rangeStart;
    [ObservableProperty] private DateTime? _rangeEnd;
    [ObservableProperty] private StoreChoice? _selectedStore;

    // ─────────────── önbaxış (yalnız FAYL 2 üçün) ───────────────

    [ObservableProperty] private bool _hasPreview;
    [ObservableProperty] private string _previewPeriodLabel = "—";
    [ObservableProperty] private int _previewEmployeeCount;
    [ObservableProperty] private int _includedFineCount;
    [ObservableProperty] private int _deferredFineCount;
    [ObservableProperty] private string _totalFineText = "—";
    [ObservableProperty] private string? _overlapNotice;
    [ObservableProperty] private string _sharePolicyStatus = "—";

    /// <summary>«Görmək = səlahiyyət» qapısı — fərdi grant/revoke daxil.</summary>
    public bool CanExportReports => _actor.HasPermission(Permission.CanExportReports);

    /// <summary>Drive düyməsi YALNIZ fayl diskə yazıldıqdan sonra aktivləşir — göndəriləcək
    /// bayt olmadan «Drive-a göndər» klikləmək mənasızdır.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendBonusPenaltyToDriveCommand))]
    private bool _canSendToDrive;

    public MonthlyReportsViewModel(
        ReportingUseCase reporting,
        IMonthlyReportFactsProvider facts,
        IMonthlyReportWriter writer,
        IFineRepository fineRepository,
        IStoreRepository stores,
        ICurrentActorContext actor,
        IDriveScopeFactory driveScopes,
        IAmbientTenantContext ambientTenant,
        IReportRecipientDirectory recipients,
        ILogger<MonthlyReportsViewModel> log)
    {
        _reporting = reporting;
        _facts = facts;
        _writer = writer;
        _fineRepository = fineRepository;
        _stores = stores;
        _actor = actor;
        _driveScopes = driveScopes;
        _ambientTenant = ambientTenant;
        _recipients = recipients;
        _log = log;

        MonthChoices = Enumerable.Range(1, ReportPeriod.MonthsInYear)
            .Select(m => new MonthChoice(m, ReportMonthNames.Az[m - 1]))
            .ToList();

        // Defolt dövr — istifadəçinin dəyişə biləcəyi BAŞLANĞIC seçimidir, biznes qərarı deyil:
        // hansı cərimənin fayla düşdüyünü təyin edən vaxt yoxlaması use case-də SERVER saatı
        // (IServerClock) ilə aparılır, bu lokal tarix yalnız seçicini doldurur.
        var today = DateTime.Today;
        YearChoices = Enumerable.Range(0, YearChoiceCount).Select(i => today.Year - i).ToList();
        _selectedYear = today.Year;
        _selectedMonth = MonthChoices[today.Month - 1];
        _rangeStart = new DateTime(today.Year, today.Month, 1);
        _rangeEnd = today;
    }

    partial void OnUseFullMonthChanged(bool value) => IsCustomRange = !value;

    partial void OnIsCustomRangeChanged(bool value) => UseFullMonth = !value;

    // ─────────────── yükləmə ───────────────

    public async Task LoadAsync()
    {
        if (!CanExportReports)
        {
            // Bura normalda çatılmır (route policy qapını bağlayır) — səlahiyyəti sonradan
            // geri alınmış açıq sessiya üçün fail-closed davranış.
            StatusMessage = "«can_export_reports» səlahiyyəti yoxdur.";
            return;
        }

        try
        {
            IsBusy = true;

            // ŞİRKƏT SEÇİMİ BU EKRANDA DEYİL — başlıqdadır və `ActingScope` ilə gəlir.
            // Əvvəl bu ekran öz seçicisini daşıyırdı; hər ekranda ayrıca seçici 40 müstəqil
            // nüsxə demək idi və biri unudulsa həmin ekran vendor Root sessiyasında sükutla
            // işləməz qalırdı. Şirkət dəyişəndə `ShellViewModel` ekranı yenidən yükləyir.
            StatusMessage = "Mağaza siyahısı yüklənir…";
            await LoadStoresAsync();

            StatusMessage = "Dövr və mağaza seçin, sonra «Önbaxışı yenilə» ilə " +
                            "premiya/cərimə faylının tərkibinə baxın.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Aylıq hesabat ekranı yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex, "Siyahılar yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Mağaza filtrini ÜÇ səviyyədə qurur: «Bütün mağazalar» → BRENDLƏR → tək mağazalar.
    ///
    /// <para>
    /// <b>Brend səviyyəsi niyə var:</b> vendor bir şirkət daxilində bir neçə brend saxlaya bilir
    /// (<c>kompasos.stores.brand</c> sxemdə <c>NOT NULL</c>). «Enza Home»-un aylıq icmalını
    /// çıxarmaq üçün istifadəçi filialları BİR-BİR seçib faylları əl ilə birləşdirməməlidir —
    /// bu, sətir itirmə və ikiqat sayma mənbəyidir.
    /// </para>
    ///
    /// <para>
    /// <b>Brend qrupu aktorun <see cref="StoreScope"/>-undan SONRA qurulur:</b> əvvəl görünən
    /// mağazalar süzülür, brend qrupları YALNIZ həmin süzülmüş dəstdən yığılır. Əks halda Store
    /// Manager «Enza Home — 12 filial» seçib görməli olmadığı 11 filialın datasını çıxarardı.
    /// Görünən filialı olmayan brend siyahıya heç düşmür.
    /// </para>
    ///
    /// <para>
    /// Tək filialı olan brend üçün ayrıca qrup sətri ƏLAVƏ EDİLMİR — həmin sətir mağaza sətrinin
    /// eyni nüsxəsi olardı və seçicidə mənasız təkrar yaradardı.
    /// </para>
    /// </summary>
    private async Task LoadStoresAsync()
    {
        StoreChoices.Clear();
        SelectedStore = null;

        var scope = ResolveTenantScopeQuiet();
        if (scope is null)
        {
            // Root sessiyada şirkət hələ seçilməyib — mağaza siyahısı da ola bilməz.
            return;
        }

        var storeScope = _actor.CurrentStoreScope;

        // Aktorun GÖRDÜYÜ mağazalar — brend qrupları da YALNIZ bu dəstdən yığılır.
        var visible = (await _stores.ListAsync(scope, includeInactive: false))
            .Where(s => storeScope.CoversStore(s.Id))
            .ToList();

        foreach (var choice in BuildStoreChoices(
                     visible, includeAllStores: storeScope.Category == StoreScopeCategory.AllStores))
        {
            StoreChoices.Add(choice);
        }

        SelectedStore = StoreChoices.FirstOrDefault();
    }

    /// <summary>
    /// Süzülmüş mağaza siyahısından seçici elementlərini qurur: «Bütün mağazalar» → BRENDLƏR →
    /// tək mağazalar.
    ///
    /// <para>
    /// <b><c>public static</c> — qəsdən:</b> bu, VM-in yeganə qeyri-trivial qaydasıdır (brendin
    /// nə vaxt qrup olması, tək filiallı brendin sıçranması, böyük/kiçik hərf fərqinin
    /// birləşdirilməsi) və onu yoxlamaq üçün 10 asılılıqlı ViewModel qurmaq lazım gəlməməlidir.
    /// Vəziyyət oxumur — girişi <paramref name="visible"/>, çıxışı siyahıdır.
    /// </para>
    ///
    /// <para>
    /// <b>Tək filiallı brend qrup YARATMIR:</b> belə sətir mağaza sətrinin eyni nüsxəsi olardı və
    /// seçicidə iki eyni sətir istifadəçini «hansı biri?» sualı qarşısında qoyardı.
    /// </para>
    ///
    /// <para>
    /// <b>Brend adı BÖYÜK/KİÇİK hərf fərqi ilə bölünmür:</b> «Enza Home» və «ENZA HOME» eyni
    /// brenddir. Əks halda vendor eyni brendin filiallarını iki ayrı sətirdə görər və aylıq
    /// icmalı natamam çıxarardı — yəni səhv SÜKUTLA az sətirli fayl kimi görünərdi.
    /// Ekranda göstərilən yazılış qrupun ƏLİFBA üzrə birinci sətrindən götürülür (deterministik).
    /// </para>
    /// </summary>
    public static IReadOnlyList<StoreChoice> BuildStoreChoices(
        IReadOnlyList<StoreRecord> visible, bool includeAllStores)
    {
        var result = new List<StoreChoice>();

        if (includeAllStores) result.Add(StoreChoice.AllStores);

        var ordered = visible
            .OrderBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();

        var brands = ordered
            .Where(s => !string.IsNullOrWhiteSpace(s.Brand))
            .GroupBy(s => s.Brand.Trim(), StringComparer.CurrentCultureIgnoreCase)
            .Where(g => g.Count() > 1)
            .OrderBy(g => g.Key, StringComparer.CurrentCulture);

        foreach (var g in brands)
        {
            var label = g.Select(s => s.Brand.Trim()).OrderBy(b => b, StringComparer.Ordinal).First();
            result.Add(StoreChoice.ForBrand(label, g.Select(s => s.Id).ToList()));
        }

        foreach (var s in ordered)
            result.Add(StoreChoice.ForStore(s.Id, s.Name));

        return result;
    }

    // ─────────────── önbaxış ───────────────

    [RelayCommand]
    private async Task RefreshPreviewAsync()
    {
        if (!CanExportReports) return;

        try
        {
            IsBusy = true;
            HasPreview = false;
            StatusMessage = "Önbaxış hazırlanır…";

            var context = await BuildBonusPenaltyAsync();
            if (context is null) return;

            ApplyPreview(context.Value.Range, context.Value.Selection);
            StatusMessage = $"Önbaxış hazırdır: {PreviewPeriodLabel}.";
        }
        catch (Exception ex) { Fail("Önbaxış", ex); }
        finally { IsBusy = false; }
    }

    private void ApplyPreview(ReportRange range, BonusPenaltySelection selection)
    {
        PreviewPeriodLabel = range.LabelAz;
        PreviewEmployeeCount = selection.Rows.Count;
        IncludedFineCount = selection.IncludedFines.Count;
        DeferredFineCount = selection.DeferredFineCount;
        TotalFineText = $"{selection.TotalFineAmount:#,##0.00} {CurrencyDisplay.Code}";
        OverlapNotice = selection.OverlapNoticeAz();
        SharePolicyStatus = selection.SharePolicy.StatusAz;
        HasPreview = true;
    }

    // ─────────────── FAYL 1 — Davamiyyət ───────────────

    /// <summary>
    /// FAYL 1. Cərimə məlumatı BU FAYLDA YOXDUR və export kilidi tətbiq olunmur —
    /// davamiyyət sətri «bir dəfə tutulur» qaydasına tabe deyil, ona görə burada
    /// <see cref="ReportingUseCase.MarkExportedAsync"/> ÇAĞIRILMIR.
    /// </summary>
    [RelayCommand]
    private async Task ExportAttendanceAsync()
    {
        if (!CanExportReports) return;

        try
        {
            IsBusy = true;
            StatusMessage = "Davamiyyət faylı hazırlanır…";

            var scope = ResolveTenantScope();
            if (scope is null) return;

            var range = await ResolveRangeAsync(scope);
            if (range is null) return;

            var storeIds = SelectedStore?.StoreIds;
            var facts = await _facts.LoadAttendanceFactsAsync(scope, range, storeIds);
            var notes = await _facts.LoadExportNotesAsync(scope, range);
            var rows = await _reporting.BuildMonthlyAttendanceRowsAsync(SynthActor(scope), facts);

            if (rows.Count == 0)
            {
                StatusMessage = $"{range.LabelAz} üçün davamiyyət sətri tapılmadı — fayl yaradılmadı.";
                return;
            }

            var bytes = await _writer.WriteAttendanceAsync(rows, range, notes);
            var path = AskSavePath(_writer.AttendanceFileName(range));
            if (path is null)
            {
                StatusMessage = "Saxlama ləğv edildi — fayl yazılmadı.";
                return;
            }

            await File.WriteAllBytesAsync(path, bytes);
            StatusMessage = $"Davamiyyət faylı yazıldı: {rows.Count} sətir → {path}";
        }
        catch (Exception ex) { Fail("Davamiyyət faylı", ex); }
        finally { IsBusy = false; }
    }

    // ─────────────── FAYL 2 — Premiya və Cərimə ───────────────

    /// <summary>
    /// FAYL 2.
    /// <para>
    /// <b>KRİTİK SIRA — (1) fayl diskə YAZILIR → (2) yalnız bundan SONRA
    /// <see cref="ReportingUseCase.MarkExportedAsync"/> → (3) cərimələr repozitoriyaya yazılır.</b>
    /// Əks sıra ilə (əvvəl işarələ, sonra yaz) diskə yazma uğursuz olsaydı, həmin cərimələr
    /// «ixrac olunub» sayılıb bir daha HEÇ VAXT tutulmazdı — pul birdəfəlik itərdi.
    /// Səhv istiqamət təhlükəsizdir: fayl yazılıb, işarələmə uğursuz olsa cərimə növbəti
    /// dövrdə yenidən namizəd olur və istifadəçi aşağıdakı xəbərdarlıq mətnini görür.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task ExportBonusPenaltyAsync()
    {
        if (!CanExportReports) return;

        try
        {
            IsBusy = true;
            StatusMessage = "Premiya və Cərimə faylı hazırlanır…";

            // Önbaxış deyil, TƏZƏ hesablama: önbaxışdan sonra etiraz bağlana/açıla bilər,
            // fayla düşən sətirlər yazıldığı andakı vəziyyəti əks etdirməlidir.
            var context = await BuildBonusPenaltyAsync();
            if (context is null) return;
            var (scope, range, selection, notes) = context.Value;

            if (selection.Rows.Count == 0)
            {
                StatusMessage = $"{range.LabelAz} üçün satış/premiya sətri tapılmadı — fayl yaradılmadı.";
                return;
            }

            var bytes = await _writer.WriteBonusPenaltyAsync(selection, range, notes);
            var path = AskSavePath(_writer.BonusPenaltyFileName(range));
            if (path is null)
            {
                // Fayl yazılmadı → HEÇ NƏ işarələnmir. Cərimələr namizəd olaraq qalır.
                StatusMessage = "Saxlama ləğv edildi — fayl yazılmadı, heç bir cərimə işarələnmədi.";
                return;
            }

            // (1) DİSKƏ YAZMA — bu sətir uğurla keçməyincə aşağıdakı işarələmə BAŞLAMIR.
            await File.WriteAllBytesAsync(path, bytes);

            // Drive addımı üçün MƏHZ bu baytlar saxlanılır (bax `_lastBonusPenaltyFile`).
            // Göndərmə AYRI düymədir: Drive əlçatmaz olsa fayl diskdə qalır və istifadəçi
            // hesabatı yenidən qurmadan sonra göndərə bilir.
            _lastBonusPenaltyFile = new PreparedReport(
                scope, range, _writer.BonusPenaltyFileName(range), bytes, SelectedStore?.StoreIds);
            CanSendToDrive = true;

            // (2) İşarələmə VƏ davamlılıq — fayl artıq diskdədir.
            // `MarkExportedAsync` `exported_period`-i həm aqreqatda qoyur, HƏM DƏ repozitoriyaya
            // yazır (əvvəl yalnız yaddaşda qalırdı və növbəti ay ikiqat tutma verirdi).
            // Saxlama use case-in İÇİNDƏDİR: burada olsaydı, hər yeni çağırış yeri
            // (planlaşdırılmış işçi, Drive-a aylıq göndəriş) onu unuda bilərdi.
            var result = await _reporting.MarkExportedAsync(scope.TenantId, selection, range.Key);

            StatusMessage = result.IsComplete
                ? $"Premiya və Cərimə faylı yazıldı: {selection.Rows.Count} işçi, " +
                  $"{result.Persisted} cərimə «{range.Key}» dövrü ilə işarələndi → {path}"
                : $"Fayl yazıldı ({path}). {result.WarningAz()}";

            if (!result.IsComplete)
                _log.LogError("İxrac işarəsi yazılmayan cərimələr: {Ids}", string.Join(", ", result.NotPersisted));

            // İxracdan sonra önbaxış köhnəlir (tutulan cərimələr artıq namizəd deyil) —
            // ekranda köhnə rəqəmi saxlamaqdansa gizlədilir; istifadəçi yenidən yeniləyir.
            HasPreview = false;
        }
        catch (Exception ex) { Fail("Premiya və Cərimə faylı", ex); }
        finally { IsBusy = false; }
    }

    // ─────────────── Drive — «aylıq cərimələri işçilərə göndər» ───────────────

    /// <summary>
    /// Diskə yazılmış «Premiya və Cərimə» faylını Google Drive-a yerləşdirir və aktiv işçilərlə
    /// paylaşır.
    ///
    /// <para>
    /// <b>DİSKƏ YAZMA İLƏ DRIVE-A GÖNDƏRMƏ AYRI ADDIMLARDIR.</b> Drive əlçatmaz olsa (token
    /// bitib, internet yoxdur, kvota dolub) diskdəki fayl və artıq qoyulmuş ixrac işarəsi
    /// TOXUNULMAZ qalır — istifadəçi hesabatı yenidən qurmadan, sadəcə bu düyməni yenidən
    /// klikləyir. Bir addımda birləşdirsəydik, Drive nasazlığı ya bütün ixracı geri qaytarardı,
    /// ya da — daha pisi — fayl yazılıb işarələnmiş, lakin heç kimə çatmamış vəziyyət yaranardı.
    /// </para>
    ///
    /// <para>
    /// <b>Hesabat YENİDƏN QURULMUR</b> — səbəb <see cref="_lastBonusPenaltyFile"/> başlığındadır:
    /// disk ixracı cərimələri artıq «ixrac olundu» işarələyib, ona görə təzə qurulan seçim BOŞ
    /// olardı və Drive-a cəriməsiz fayl gedərdi.
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSendToDrive))]
    private async Task SendBonusPenaltyToDriveAsync()
    {
        if (!CanExportReports) return;
        if (_lastBonusPenaltyFile is not PreparedReport prepared)
        {
            StatusMessage = "Əvvəlcə «Premiya və Cərimə» faylını diskə yazın — Drive-a məhz həmin fayl göndərilir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Hesabat Google Drive-a göndərilir…";

            var drive = _driveScopes.CreateForCurrentTenant();
            if (drive is null)
            {
                // Sükutla dayanmırıq — səbəb AÇIQ göstərilir (login yoxdur / Root sessiya).
                StatusMessage = $"Drive-a göndərilmədi: {_ambientTenant.UnavailableReasonAz}";
                return;
            }

            var recipients = await _recipients.GetActiveRecipientsAsync(
                prepared.Scope, prepared.Scope.TenantId, prepared.StoreIds);

            var publication = await drive.Reports.PublishAsync(
                prepared.Scope, prepared.Scope.TenantId,
                new DateTimeOffset(prepared.Range.Start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
                prepared.FileName, prepared.Content, recipients.Emails);

            StatusMessage = BuildDriveStatus(publication, recipients);

            _log.LogInformation(
                "MONTHLY_REPORT_SENT_TO_DRIVE period={Period} file_id={FileId} shared={Shared} " +
                "failed={Failed} missing_email={Missing}",
                prepared.Range.Key, publication.FileId, publication.SharedCount,
                publication.FailedRecipients.Count, recipients.MissingEmailNames.Count);
        }
        catch (Exception ex) { Fail("Drive-a göndərmə", ex); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Yekun mətn. <b>Qismən uğur SÜKUTLA «uğurlu» sayılmır:</b> icazə verilə bilməyən ünvanlar
    /// və e-poçtu qeydə alınmamış işçilər ayrıca sadalanır — «hamısına göndərildi» mesajı həmin
    /// işçilərin hesabatı heç vaxt görməyəcəyini gizlətməməlidir.
    /// </summary>
    /// <remarks>
    /// <c>public static</c> — saf mətn funksiyasıdır (vəziyyət oxumur) və regressiya testi onu
    /// VM-i qurmadan çağırır: VM konstruktoru 10 asılılıq tələb edir, halbuki yoxlanılan şey
    /// yalnız «hansı problem mətndə görünür» sualıdır.
    /// </remarks>
    public static string BuildDriveStatus(MonthlyFineReportPublication publication, ReportRecipients recipients)
    {
        var text = $"Hesabat Drive-a yükləndi və {publication.SharedCount} işçi ilə paylaşıldı. " +
                   $"Keçid: {publication.WebViewLink}";

        if (publication.FailedRecipients.Count > 0)
        {
            var names = string.Join(", ", publication.FailedRecipients.Keys.Take(5));
            text += $" | {publication.FailedRecipients.Count} ünvana icazə verilmədi ({names}" +
                    (publication.FailedRecipients.Count > 5 ? ", …" : string.Empty) +
                    ") — bu işçilər faylı AÇA BİLMƏYƏCƏK.";
        }

        if (recipients.MissingEmailNames.Count > 0)
        {
            var names = string.Join(", ", recipients.MissingEmailNames.Take(5));
            text += $" | {recipients.MissingEmailNames.Count} işçinin bildiriş e-poçtu qeydə alınmayıb ({names}" +
                    (recipients.MissingEmailNames.Count > 5 ? ", …" : string.Empty) + ") — onlara göndərilmədi.";
        }

        return text;
    }

    // ─────────────── köməkçilər ───────────────

    private readonly record struct BonusPenaltyContext(
        TenantScope Scope,
        ReportRange Range,
        BonusPenaltySelection Selection,
        IReadOnlyDictionary<Guid, string> Notes);

    private async Task<BonusPenaltyContext?> BuildBonusPenaltyAsync()
    {
        var scope = ResolveTenantScope();
        if (scope is null) return null;

        var range = await ResolveRangeAsync(scope);
        if (range is null) return null;

        var storeIds = SelectedStore?.StoreIds;
        var salesFacts = await _facts.LoadSalesFactsAsync(scope, range, storeIds);

        // Cərimələr SÜZÜLMƏMİŞ gəlir — hansının tutulacağı domen qaydasıdır (Fine.IsExportable),
        // SQL qaydası deyil. Süzgəc use case-in içindədir.
        var fines = await _facts.LoadFinesForRangeAsync(scope, range, storeIds);
        var notes = await _facts.LoadExportNotesAsync(scope, range);

        var selection = await _reporting.BuildBonusPenaltyAsync(SynthActor(scope), salesFacts, fines);
        return new BonusPenaltyContext(scope, range, selection, notes);
    }

    /// <summary>
    /// Tam ay → hədd yoxdur; xüsusi aralıq → Root həddi (<c>REPORT_RANGE_MAX_DAYS</c>) tətbiq olunur.
    /// <see cref="ReportRangeTooLongException"/> və digər <see cref="ReportPeriodException"/>-lərin
    /// ÖZ mətni göstərilir — orada nə etməli olduğu yazılıb («aralığı qısaldın və ya Root-dan
    /// həddi artırın»); generik «Xəta» mətni bu təlimatı gizlədərdi.
    /// </summary>
    private async Task<ReportRange?> ResolveRangeAsync(TenantScope scope)
    {
        try
        {
            if (UseFullMonth)
                return _reporting.ResolveMonth(SelectedYear, SelectedMonth.Number);

            if (RangeStart is not DateTime start || RangeEnd is not DateTime end)
            {
                StatusMessage = "Xüsusi aralıq üçün həm başlanğıc, həm bitmə tarixi seçilməlidir.";
                return null;
            }

            return await _reporting.ResolveRangeAsync(
                scope.TenantId, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end));
        }
        catch (ReportPeriodException ex)
        {
            // ReportRangeTooLongException da bu ailədəndir — mesajı olduğu kimi ötürülür.
            _log.LogInformation(ex, "Hesabat dövrü qəbul edilmədi");
            StatusMessage = ex.Message;
            KompasDialog.Show(ex.Message, "Dövr seçimi", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    /// <summary>
    /// Hesabat həmişə BİR tenant-in sənədidir — Root (cross-tenant) scope ilə fakt sorğusu
    /// <see cref="IMonthlyReportFactsProvider"/>-də qadağandır (cross-tenant sətirlərin bir
    /// Excel faylında qarışması məlumat sızmasıdır).
    ///
    /// <para>
    /// <b>Root üçün qapı BAĞLI DEYİL, SEÇİMƏ ÇEVRİLİB.</b> Əvvəl bu metod Root sessiyada
    /// sadəcə <c>null</c> qaytarırdı — nəticədə vendor ÖZ PC-sindən heç bir müştəri şirkətinin
    /// aylıq hesabatını çıxara bilmirdi. İndi vendor şirkəti AÇIQ seçir və seçilmiş şirkətin
    /// konkret <see cref="TenantScope"/>-u qurulur. Qadağa pozulmur: bir fayl yenə də BİR
    /// şirkətin sətirlərini daşıyır; qarışmanı yaradan «Root scope ilə sorğu» halı isə heç vaxt
    /// baş vermir.
    /// </para>
    /// </summary>
    private TenantScope? ResolveTenantScope()
    {
        var scope = ResolveTenantScopeQuiet();
        if (scope is null)
        {
            StatusMessage = "Hesabat hansı şirkət üçün çıxarılacaq? Başlıqdakı «Şirkət» " +
                            "seçicisindən şirkəti seçin.";
        }
        return scope;
    }

    /// <summary>
    /// <see cref="ResolveTenantScope"/>-un mesaj YAZMAYAN variantı — siyahı yükləmə yollarında
    /// istifadə olunur. Ayrı olması qəsdəndir: ekran ilk açılanda mağaza siyahısının hələ
    /// yüklənməməsi XƏTA deyil, ona görə istifadəçiyə xəbərdarlıq mətni göstərilməməlidir.
    /// </summary>
    private TenantScope? ResolveTenantScopeQuiet()
    {
        // MƏRKƏZİ SEAM. Əvvəl bu ekran ÖZ şirkət seçicisini daşıyırdı; indi seçim başlıqda
        // bir dəfə edilir və `ActingScope` onu bütün ekranlara paylayır. Ekran-ekran seçici
        // yanaşması 40 ekranda 40 müstəqil nüsxə demək idi — biri unudulsa həmin ekran
        // vendor Root sessiyasında sükutla işləməz qalardı.
        var scope = _actor.ActingScope;
        return scope.IsRoot ? null : scope;
    }

    /// <summary>
    /// Use case <see cref="Employee"/> aqreqatı tələb edir (səlahiyyət yoxlaması domendədir).
    /// Sessiya aktoru DB-dən oxunmur — <see cref="ICurrentActorContext"/>-dən sintez edilir və
    /// yalnız yaddaşda yaşayır. Sessiyanın EFFEKTİV səlahiyyəti (fərdi grant daxil) sintetik
    /// aqreqata override kimi köçürülür ki, rol-defoltunda flag olmayan, lakin fərdi grant almış
    /// istifadəçi izahsız <c>UnauthorizedAccessException</c> almasın.
    /// </summary>
    private Employee SynthActor(TenantScope scope)
    {
        var actor = new Employee(
            employeeId: _actor.ActorId,
            tenantId: scope.TenantId,
            position: Position.CreateSystemRole(_actor.ActorRole),
            name: new EmployeeName("Aktor", "Sessiya"),
            hasPin: true);

        if (CanExportReports)
        {
            actor.ApplyOverride(new PermissionOverride(
                Permission.CanExportReports, PermissionEffect.Grant, _actor.ActorId));
        }
        return actor;
    }

    private static string? AskSavePath(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Hesabat faylını saxla",
            FileName = defaultFileName,
            DefaultExt = ".xlsx",
            Filter = "Excel iş kitabı (*.xlsx)|*.xlsx",
            OverwritePrompt = true,
            AddExtension = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void Fail(string action, Exception ex)
    {
        _log.LogWarning(ex, "Aylıq hesabat: {Action} uğursuz", action);
        StatusMessage = $"{action} uğursuz oldu: {ex.Message}";
        KompasDialog.Show(ex.Message, $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

/// <summary>Dövr seçicisinin ay elementi — ad <see cref="ReportMonthNames.Az"/>-dan gəlir
/// (maşının dilindən ASILI DEYİL, bax həmin tipin başlığı).</summary>
public sealed record MonthChoice(int Number, string NameAz)
{
    public override string ToString() => NameAz;
}

/// <summary>
/// Mağaza filtri elementi — ÜÇ səviyyəni bir siyahıda birləşdirir: «bütün mağazalar», BREND
/// (bir neçə filial) və tək mağaza.
///
/// <para>
/// <b>NİYƏ <c>Guid?</c> DEYİL, SİYAHI:</b> vendor bir şirkət daxilində bir neçə brend saxlaya
/// bilir (<c>kompasos.stores.brand</c> — sxemdə <c>NOT NULL</c>, hər mağazada dolu). «Enza Home»
/// seçimi həmin brendin BÜTÜN filiallarını bir hesabata yığmalıdır. Tək <c>Guid?</c> ilə bu
/// yalnız «bir mağaza» ya «hamısı» kimi ifadə oluna bilərdi — brend arada qalırdı.
/// </para>
///
/// <para>
/// <b>Brend adı SQL-ə DÜŞMÜR.</b> Seçim burada mağaza id-lərinə çevrilir; sorğu indeksli
/// <c>store_id</c> üzərində qalır. Beləliklə brendin adı sonradan dəyişsə (yazılış düzəlişi)
/// hesabat sorğusu qırılmır və brend adı üzrə mətn müqayisəsi SQL-də təkrarlanmır.
/// </para>
/// </summary>
/// <param name="StoreIds"><c>null</c> → süzgəc yoxdur (tenant-in hamısı). Dolu → yalnız o mağazalar.</param>
/// <param name="Brand">Brend seçimidirsə brendin adı; digər hallarda <c>null</c>.</param>
public sealed record StoreChoice(string NameAz, IReadOnlyList<Guid>? StoreIds, string? Brand = null)
{
    public static StoreChoice AllStores { get; } = new("Bütün mağazalar", null);

    public static StoreChoice ForStore(Guid id, string name) => new(name, new[] { id });

    /// <summary>Brend qrupu. Filial sayı ETİKETDƏ göstərilir — istifadəçi «Enza Home» seçəndə
    /// neçə filialın hesabata düşdüyünü faylı açmadan ƏVVƏL görməlidir.</summary>
    public static StoreChoice ForBrand(string brand, IReadOnlyList<Guid> ids) =>
        new($"{brand} — {ids.Count} filial", ids, brand);

    /// <summary>Tək mağaza seçimidirsə onun id-si; «hamısı» və brend qrupunda <c>null</c>.</summary>
    public Guid? SingleStoreId => StoreIds is { Count: 1 } ? StoreIds[0] : null;

    public override string ToString() => NameAz;
}
