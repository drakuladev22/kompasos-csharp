using KompasOS.Core.Domain.Policies;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Documents;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Compliance;

/// <summary>
/// SPEC Faza 7 — Bloklayıcı sənədlərin cari uyğunluq hesabatı.
/// <see cref="DocumentComplianceUseCase"/> heç bir icazə yoxlamır (fail-open məsləhət);
/// ekranın özü matrisdən HR/CanManageEmployeeDocuments qrupu üçün açılır.
/// </summary>
public partial class DocumentComplianceViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _directory;
    private readonly DocumentComplianceUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DocumentComplianceViewModel> _log;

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

    public ObservableCollection<EmployeeChoice> Employees { get; } = new();
    public ObservableCollection<ComplianceRow> Findings { get; } = new();

    /// <summary>Y-18 — işçi siyahısının nəsil sayğacı.</summary>
    private readonly LoadGeneration _screenLoads = new();

    /// <summary>
    /// Y-18 — uyğunluq tapıntıları. İKİ mənbədən tetiklənir (işçi seçimi və xəbərdarlıq
    /// pəncərəsi), ona görə paralel yükləmə adi haldır. Bloklayıcı sənəd sayı SƏHV işçiyə
    /// aid görünsə, HR həmin adamı işə buraxmaq/buraxmamaq qərarını səhv verər.
    /// </summary>
    private readonly LoadGeneration _findingLoads = new();

    [ObservableProperty] private EmployeeChoice? _selectedEmployee;
    [ObservableProperty] private int _expiryWarningDays = DocumentRuleEvaluator.DefaultExpiryWarningDays;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _blockingCount;
    [ObservableProperty] private int _expiringCount;

    private readonly ISystemLimits? _limits;

    /// <param name="limits">
    /// <c>EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS</c> mənbəyi (#78). Açar DB-də ÜÇ PİLLƏLİ
    /// siyahıdır (<c>30,14,7</c>), kod isə tək 14 günlük sabitə düşürdü — yəni ilk
    /// xəbərdarlıq 30-cu gün əvəzinə 14-cü gün gəlirdi və HR-in iki həftəsi itirdi.
    /// </param>
    public DocumentComplianceViewModel(
        IEmployeeDirectory directory,
        DocumentComplianceUseCase useCase,
        ICurrentActorContext actor,
        ILogger<DocumentComplianceViewModel> log,
        ISystemLimits? limits = null)
    {
        _directory = directory;
        _useCase = useCase;
        _actor = actor;
        _log = log;
        _limits = limits;
    }

    /// <summary>
    /// Xəbərdarlıq pəncərəsini limitlərdən oxuyur.
    ///
    /// <para>
    /// Dəyər CSV-dir (<c>30,14,7</c>) — çoxpilləli xatırlatma nəzərdə tutulub. Evaluator
    /// tək pəncərə qəbul etdiyi üçün <b>ƏN BÖYÜK</b> dəyər götürülür: ilk xəbərdarlıq ən
    /// erkən pillədə görünməlidir, kiçik pillələr onsuz da onun içindədir.
    /// </para>
    /// </summary>
    internal static int ParseWarningDays(string? raw, int fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;

        var best = 0;
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part.Trim(), out var v) && v > best && v <= 365) best = v;
        }
        return best > 0 ? best : fallback;
    }

    private async Task RefreshWarningWindowAsync(CancellationToken ct = default)
    {
        if (_limits is null) return;
        try
        {
            var raw = await _limits
                .GetStringAsync(_actor.CurrentScope, SystemLimitKey.EmployeeDocumentExpiryWarningDays, ct)
                .ConfigureAwait(true);
            ExpiryWarningDays = ParseWarningDays(raw, DocumentRuleEvaluator.DefaultExpiryWarningDays);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "DOCUMENT_EXPIRY_WINDOW_FALLBACK");
        }
    }

    public async Task LoadAsync()
    {
        // #78 — xəbərdarlıq pəncərəsi `system_limits`-dən (CSV «30,14,7»); əvvəl kod
        // tək 14 günlük sabitə düşürdü və HR ilk xəbərdarlığı iki həftə GEC alırdı.
        await RefreshWarningWindowAsync().ConfigureAwait(true);

        var load = _screenLoads.Begin();
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);

            if (load.IsStale) return;

            Employees.Clear();
            foreach (var e in list.OrderBy(e => e.FullName))
                Employees.Add(new EmployeeChoice(e.Id, e.FullName));

            if (Employees.Count > 0 && SelectedEmployee is null)
                SelectedEmployee = Employees.First();
            else if (SelectedEmployee is not null)
                await LoadFindingsAsync();

            // UĞUR YOLUNDA da status yenilənir: əvvəl yalnız «İşçilər yüklənir…» yazılırdı
            // və uğurlu yükləmədən sonra ekranın altında ELƏ O qalırdı.
            StatusMessage = Employees.Count == 0
                ? "Bu şirkət üçün aktiv işçi yoxdur."
                : $"{Employees.Count} aktiv işçi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı yüklənmədi");
            if (!load.IsStale) StatusMessage = UserFacingError.Describe(ex);
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    partial void OnSelectedEmployeeChanged(EmployeeChoice? value) => _ = LoadFindingsAsync();

    partial void OnExpiryWarningDaysChanged(int value)
    {
        if (value <= 0) return;
        _ = LoadFindingsAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadFindingsAsync();

    private async Task LoadFindingsAsync()
    {
        var load = _findingLoads.Begin();

        var employee = SelectedEmployee;
        if (employee is null)
        {
            Findings.Clear();
            BlockingCount = 0;
            ExpiringCount = 0;
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = $"«{employee.FullName}» üçün sənədlər yoxlanılır…";
            var window = ExpiryWarningDays > 0 ? ExpiryWarningDays : DocumentRuleEvaluator.DefaultExpiryWarningDays;
            var findings = await _useCase.ReviewAsync(ScopeTenantId, employee.Id, window);

            // Y-18: gözləmə müddətində başqa işçi seçilibsə (və ya pəncərə dəyişibsə) bu
            // tapıntılar BAŞQA adama aiddir — «bloklayıcı sənəd» sayı səhv adla göstərilərdi.
            if (load.IsStale) return;

            Findings.Clear();
            foreach (var f in findings)
                Findings.Add(new ComplianceRow(f));
            BlockingCount = Findings.Count(f => f.IsBlocking);
            ExpiringCount = Findings.Count - BlockingCount;
            StatusMessage = Findings.Count == 0
                ? "Bloklayıcı problem tapılmadı — bütün bloklayıcı sənədlər aktivdir."
                : $"{Findings.Count} tapıntı ({BlockingCount} bloklayır, {ExpiringCount} xəbərdarlıq).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Uyğunluq hesabatı alınmadı");
            if (!load.IsStale) StatusMessage = UserFacingError.Describe(ex);
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }
}

public sealed class ComplianceRow
{
    public ComplianceRow(DocumentRuleFinding f)
    {
        DocType = f.DocType;
        DocNumber = string.IsNullOrWhiteSpace(f.DocNumber) ? "—" : f.DocNumber!;
        ExpiryText = f.ExpiryDate.ToString("dd.MM.yyyy");
        IsBlocking = f.IsBlockingNow;
        SeverityText = f.Severity == DocumentFindingSeverity.Expired ? "MÜDDƏTİ BİTİB" : "Yaxınlaşır";
        StatusColor = IsBlocking ? "State.Danger" : "State.Warning";
        DaysText = f.DaysUntilExpiry >= 0
            ? $"{f.DaysUntilExpiry} gün qaldı"
            : $"{-f.DaysUntilExpiry} gün əvvəl bitib";
    }

    public string DocType { get; }
    public string DocNumber { get; }
    public string ExpiryText { get; }
    public bool IsBlocking { get; }
    public string SeverityText { get; }
    public string StatusColor { get; }
    public string DaysText { get; }
}
