using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Documents;

/// <summary>
/// SPEC Faza 7 — İşçi sənədləri (müqavilə, tibbi arayış, sertifikat, vəs.) idarəetməsi.
/// <see cref="EmployeeDocumentsUseCase"/>-ə həvalə edir; icazə <see cref="Permission.CanManageEmployees"/>.
/// <para>
/// <b>Fiziki DELETE yoxdur:</b> «Sil» düyməsi yerinə «Deaktiv et» — soft delete səbəb tələb edir
/// (minimum <see cref="EmployeeDocument.MinDeactivationReasonLength"/> simvol). Müddəti bitmiş
/// sənəd keçmiş qərarlarını sübut edir və tarixçədə qalır.
/// </para>
/// <para>
/// <b>Xəbərdarlıq pəncərəsi (14 gün):</b> <see cref="EmployeeDocumentsUseCase.ListExpiringAsync"/>
/// asOf + windowDays arasında müddəti bitəcək sənədləri gətirir (aktor yoxdur — planlayıcı işidir).
/// </para>
/// </summary>
public partial class EmployeeDocumentsViewModel : ObservableObject
{
    private const int ExpiryWindowDays = 14;

    private readonly IEmployeeDirectory _directory;
    private readonly IEmployeeDocumentRepository _repo;
    private readonly EmployeeDocumentsUseCase _docs;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<EmployeeDocumentsViewModel> _log;

    public ObservableCollection<EmployeeChoice> Employees { get; } = new();
    public ObservableCollection<DocumentRow> Documents { get; } = new();
    public ObservableCollection<DocumentRow> Expiring { get; } = new();

    /// <summary>Y-18 — ekranın ümumi yüklənməsi (işçi siyahısı + müddəti bitənlər).</summary>
    private readonly LoadGeneration _screenLoads = new();

    /// <summary>
    /// Y-18 — seçilmiş işçinin SƏNƏDLƏRİ. Ayrı sayğac: seçim sürətlə dəyişəndə gec qayıdan
    /// köhnə sorğu başqa işçinin sənədlərini cari işçinin adı altında göstərərdi.
    /// </summary>
    private readonly LoadGeneration _documentLoads = new();

    [ObservableProperty] private EmployeeChoice? _selectedEmployee;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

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

    public EmployeeDocumentsViewModel(
        IEmployeeDirectory directory,
        IEmployeeDocumentRepository repo,
        EmployeeDocumentsUseCase docs,
        ICurrentActorContext actor,
        ILogger<EmployeeDocumentsViewModel> log)
    {
        _directory = directory;
        _repo = repo;
        _docs = docs;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        var load = _screenLoads.Begin();
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər və müddəti bitən sənədlər yüklənir…";

            // Y-18: hər İKİ sorğu əvvəlcə tamamlanır, kolleksiyalar yalnız bundan sonra
            // dəyişdirilir. Şirkət keçidi (Root başlıqdan) ekranı yenidən yükləyir —
            // köhnə şirkətin sətirləri yeni siyahıya qarışmamalıdır.
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);
            var expiring = await _docs.ListExpiringAsync(ScopeTenantId, ExpiryWindowDays);

            if (load.IsStale) return;

            Employees.Clear();
            foreach (var s in list.OrderBy(s => s.FullName))
                Employees.Add(new EmployeeChoice(s.Id, s.FullName));

            Expiring.Clear();
            foreach (var d in expiring.OrderBy(d => d.ExpiryDate))
                Expiring.Add(new DocumentRow(d));

            if (Employees.Count > 0 && SelectedEmployee is null)
                SelectedEmployee = Employees.First();

            StatusMessage = $"{Expiring.Count} sənəd {ExpiryWindowDays} gün ərzində müddəti bitir.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Sənəd siyahısı yüklənmədi");
            if (!load.IsStale) StatusMessage = "Xəta: log-a baxın.";
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    partial void OnSelectedEmployeeChanged(EmployeeChoice? value) => _ = LoadDocumentsAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task LoadDocumentsAsync()
    {
        var load = _documentLoads.Begin();

        var employee = SelectedEmployee;
        if (employee is null)
        {
            Documents.Clear();
            return;
        }
        try
        {
            IsBusy = true;
            var list = await _repo.ListForEmployeeAsync(_actor.CurrentScope, employee.Id);

            // Y-18: seçim dəyişibsə bu sənədlər BAŞQA işçiyə aiddir. `Clear()` da buradadır —
            // yuxarıda olsaydı iki yükləmə növbə ilə təmizləyib dublikat sətir yaradardı.
            if (load.IsStale) return;

            Documents.Clear();
            foreach (var d in list.OrderByDescending(d => d.IsActive).ThenBy(d => d.DocType))
                Documents.Add(new DocumentRow(d));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi sənədləri yüklənmədi");
            if (!load.IsStale) StatusMessage = "Xəta: log-a baxın.";
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    private bool CanManage() =>
        _actor.HasPermission(Permission.CanManageEmployees);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task AddDocument()
    {
        if (SelectedEmployee is null) return;

        // Növ AÇILAN SİYAHIDAN seçilir. Əvvəl sərbəst mətn soruşulurdu və eyni sənəd
        // «MUQAVILE»/«MÜQAVİLƏ»/«muqavile» kimi üç fərqli növ kimi yazılırdı; `DocType`
        // yaradılışdan sonra dəyişmədiyi üçün səhvi düzəltmək də mümkün deyildi.
        var type = PromptForDocumentType();
        if (type is null) return;

        // Y-56 — bu SƏBƏB deyil: sahə öz hintini və tək-sətir rejimini alır.
        var number = ReasonInputWindow.Prompt(
            "Sənəd nömrəsi",
            "Sənəd nömrəsi (istəyə bağlı, boş qoyulur olur — «-» yazın atmaq üçün).",
            minLength: 1,
            hint: "Sənəd nömrəsi",
            multiline: false);

        // Müddət: əvvəl `expiryDate: null` HARDCODE idi — yəni bitmə tarixi heç vaxt
        // təyin oluna bilmirdi və 14 günlük xəbərdarlıq siyahısı həmişə boş qalırdı.
        var entry = EmployeeDocumentTypeCatalog.TryDescribe(type);
        var expiry = DateInputWindow.Prompt(
            "Sənədin bitmə tarixi",
            $"«{EmployeeDocumentTypeCatalog.Describe(type)}» sənədinin etibarlılıq müddəti. "
            + $"Bitməsinə {ExpiryWindowDays} gün qalmış xəbərdarlıq siyahısında görünəcək.",
            fieldLabel: "Bitmə tarixi",
            // Adətən müddətli olan növlərdə defolt bir illik müddət təklif olunur; müddətsiz
            // növlərdə qutucuq işarəli açılır. İkisi də yalnız DEFOLTDUR, məcburiyyət deyil.
            initial: entry?.UsuallyExpires == true
                ? DateOnly.FromDateTime(DateTime.Today.AddYears(1))
                : null);
        if (expiry is null) return;   // ləğv — sənəd YARADILMIR

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var doc = await _docs.AddAsync(
                ScopeTenantId, actor, SelectedEmployee.Id,
                type, number == "-" ? null : number, fileRef: null,
                expiryDate: expiry.Date, isBlocking: false);
            StatusMessage = $"Əlavə edildi: {EmployeeDocumentTypeCatalog.Describe(doc.DocType)} "
                + $"({doc.Id.ToString("N")[..8]}).";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Sənəd əlavəsi uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Sənəd növünü kataloqdan seçdirir; «Digər» seçilərsə sərbəst kod soruşur.
    ///
    /// <para>
    /// <b>Niyə «Digər» saxlanılır:</b> kataloq TƏKLİFDİR, məhdudiyyət deyil. Müştəriyə xas
    /// sənəd növü (məs. daxili razılıq forması) proqram yenilənməsini gözləməməlidir.
    /// </para>
    /// </summary>
    private static string? PromptForDocumentType()
    {
        var options = EmployeeDocumentTypeCatalog.All
            .Select(e => (Key: e.Code, Label: $"{e.Label}  ({e.Code})"))
            .Append((Key: EmployeeDocumentTypeCatalog.OtherCode, Label: "Digər — kodu özüm yazıram"))
            .ToList();

        var chosen = ChoiceInputWindow.Prompt(
            "Sənəd növü",
            "Növü seçin. Seçim yaradılışdan sonra DƏYİŞMİR — səhv olsa sətir deaktiv edilib "
            + "yenidən yaradılmalıdır.",
            options);
        if (chosen is null) return null;

        if (!string.Equals(chosen, EmployeeDocumentTypeCatalog.OtherCode, StringComparison.Ordinal))
            return chosen;

        var custom = ReasonInputWindow.Prompt(
            "Digər sənəd növü",
            "Növ kodu (latın hərfləri, məs. RAZILIQ_FORMASI). Yaradılışdan sonra dəyişmir.",
            EmployeeDocument.MinDocTypeLength,
            hint: "Növ kodu",
            multiline: false);
        return custom is null ? null : EmployeeDocumentTypeCatalog.Normalize(custom);
    }

    /// <summary>
    /// Mövcud sənədin bitmə tarixini dəyişir. <see cref="EmployeeDocument.DocType"/>-dan
    /// fərqli olaraq müddət DƏYİŞƏ BİLƏR (müqavilə uzadılır, arayış yenilənir) — bu düymə
    /// olmasa səhv daxil edilmiş tarix yalnız sətri deaktiv etməklə düzəldilərdi.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ChangeExpiry(DocumentRow row)
    {
        if (row is null) return;
        if (!row.Document.IsActive)
        {
            KompasDialog.Show("Deaktiv sənədin müddəti dəyişdirilə bilməz.", "Deaktiv sənəd",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var expiry = DateInputWindow.Prompt(
            "Müddəti dəyiş",
            $"«{row.DocTypeLabel}» sənədinin bitmə tarixi.",
            fieldLabel: "Bitmə tarixi",
            initial: row.Document.ExpiryDate);
        if (expiry is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _docs.UpdateAsync(
                ScopeTenantId, actor, row.Id,
                row.Document.DocNumber, expiry.Date, row.Document.IsBlocking);
            StatusMessage = expiry.Date is DateOnly d
                ? $"«{row.DocTypeLabel}» → bitmə tarixi: {d:dd.MM.yyyy}."
                : $"«{row.DocTypeLabel}» → müddətsiz.";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Müddət dəyişikliyi uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ToggleBlocking(DocumentRow row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _docs.UpdateAsync(
                ScopeTenantId, actor, row.Id,
                row.Document.DocNumber, row.Document.ExpiryDate, !row.Document.IsBlocking);
            StatusMessage = $"«{row.DocTypeLabel}» → bloklayıcı: {(!row.Document.IsBlocking)}.";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Yeniləmə uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Deactivate(DocumentRow row)
    {
        if (row is null) return;
        if (!row.Document.IsActive)
        {
            KompasDialog.Show("Sənəd artıq deaktivdir.", "Deaktiv sənəd",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var reason = ReasonInputWindow.Prompt(
            "Sənədi deaktiv et",
            $"«{row.DocTypeLabel}» sənədi soft-delete edilir. Səbəb " +
            $"(minimum {EmployeeDocument.MinDeactivationReasonLength} simvol):",
            EmployeeDocument.MinDeactivationReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _docs.DeactivateAsync(ScopeTenantId, actor, row.Id, reason);
            StatusMessage = $"Deaktiv edildi: {row.DocTypeLabel}.";
            await LoadDocumentsAsync();
        }
        catch (Exception ex) { Warn(ex, "Deaktivasiya uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        // hasPin: true — Employee ctor "hasPin, VEYA username+hasPassword" invariantını
        // sxematik təmin edir; UI transient synth actor real DB-yə yazılmır.
        return new Employee(
            employeeId: _actor.ActorId,
            tenantId: ScopeTenantId,
            position: position,
            name: new EmployeeName("Aktor", "Sessiya"),
            hasPin: true);
    }

    private void Warn(Exception ex, string title)
    {
        _log.LogWarning(ex, title);
        KompasDialog.Show(UserFacingError.Describe(ex), title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed record EmployeeChoice(Guid Id, string FullName)
{
    public override string ToString() => FullName;
}

public sealed class DocumentRow
{
    public DocumentRow(EmployeeDocument doc)
    {
        Document = doc;
        Id = doc.Id;
        DocType = doc.DocType;
        // Ekranda insan dilində ad göstərilir, xam kod («MUQAVILE») deyil. Kataloqda
        // olmayan köhnə kodlar OLDUĞU kimi qalır — bax `EmployeeDocumentTypeCatalog`.
        DocTypeLabel = EmployeeDocumentTypeCatalog.Describe(doc.DocType);
        DocNumber = doc.DocNumber ?? "—";
        ExpiryText = doc.ExpiryDate?.ToString("dd.MM.yyyy") ?? "Müddətsiz";
        BlockingText = doc.IsBlocking ? "Bloklayıcı" : "Xəbərdarlıq";
        StatusText = doc.IsActive ? "Aktiv" : "Deaktiv";
        IsActive = doc.IsActive;
    }
    public EmployeeDocument Document { get; }
    public Guid Id { get; }
    /// <summary>Bazadakı xam kod — audit mətnlərində və axtarışda işlənir.</summary>
    public string DocType { get; }
    /// <summary>Ekran adı (kataloqdan); kataloqda olmayan kod üçün kodun özü.</summary>
    public string DocTypeLabel { get; }
    public string DocNumber { get; }
    public string ExpiryText { get; }
    public string BlockingText { get; }
    public string StatusText { get; }
    public bool IsActive { get; }
}
