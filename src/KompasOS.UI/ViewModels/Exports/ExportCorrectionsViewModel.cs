using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Exports;

/// <summary>
/// FAZA 6 / Y-62 — export manual düzəlişlərinin ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="ExportPreflightUseCase.RecordCorrectionAsync"/> və
/// <see cref="ExportPreflightUseCase.ListCorrectionsAsync"/> tam yazılmışdı, DB cədvəli
/// (<c>export_manual_corrections</c>) mövcud idi, <c>can_manage_export_corrections</c> flag-i
/// kataloqdaydı — LAKİN heç birinin çağıranı yox idi. Yəni HR aylıq tabeldəki bir səhvi
/// düzəltmək istəyəndə yeganə yol mənbə cədvəlinə əl ilə müdaxilə etmək olardı.
/// </para>
///
/// <para>
/// <b>Model (use case-in qərarının güzgüsü):</b> düzəliş <c>attendance_records</c>-a
/// YAZILMIR — o, kamera-təsdiqli FAKTdır. Düzəliş onun ÜSTÜNDƏ ayrıca sətirdir və export
/// anında tətbiq olunur; hər iki rəqəm (köhnə/yeni) həmişə görünür, müəllif və səbəb isə
/// audit izindədir. Ekran da məhz bunu göstərir: cədvəldə «Köhnə» və «Yeni» AYRI sütunlardır.
/// </para>
///
/// <para>
/// <b>Səbəb məcburidir</b> (<see cref="ExportPreflightUseCase.MinReasonLength"/> simvol).
/// Bu, DB CHECK-inin güzgüsüdür: qısa səbəb bazadan geri dönərdi, ona görə istifadəçi
/// mətnini itirməsin deyə UI qabaqcadan xəbərdarlıq edir.
/// </para>
/// </summary>
public partial class ExportCorrectionsViewModel : ObservableObject
{
    private readonly ExportPreflightUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ExportCorrectionsViewModel> _log;

    public ObservableCollection<ExportCorrectionRow> Corrections { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private DateTime _rangeStart = DateTime.Today.AddDays(-30);
    [ObservableProperty] private DateTime _rangeEnd = DateTime.Today;

    // ── yeni düzəliş formu ──
    [ObservableProperty] private string _employeeIdText = string.Empty;
    [ObservableProperty] private DateTime _targetDate = DateTime.Today;
    [ObservableProperty] private string _fieldCode = "worked_minutes";
    [ObservableProperty] private string _oldValue = string.Empty;
    [ObservableProperty] private string _newValue = string.Empty;
    [ObservableProperty] private string _reason = string.Empty;

    /// <summary>Səbəbin minimum uzunluğu — XAML-də ipucu kimi göstərilir.</summary>
    public static int MinReasonLength => ExportPreflightUseCase.MinReasonLength;

    /// <summary>
    /// «Görmək = səlahiyyət» qaydası: düzəliş formu yalnız flag daşıyana görünür.
    /// Marşrut qapısı da eyni flag-dədir — ikisi ayrılsa <c>MenuRouteParityTests</c> sınar.
    /// </summary>
    public bool CanManageCorrections => _actor.HasPermission(Permission.CanManageExportCorrections);

    public ExportCorrectionsViewModel(
        ExportPreflightUseCase useCase,
        ICurrentActorContext actor,
        ILogger<ExportCorrectionsViewModel> log)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = null;
        try
        {
            // Root (cross-tenant) sessiya: düzəlişlər bir şirkətin sənədidir və
            // `TenantScope.Create(Root sentinel)` AÇIQ istisna atır. Yoxlama olmasaydı ekran
            // izahsız xəta göstərərdi.
            if (_actor.ActingScope.IsRoot)
            {
                StatusMessage = "İxrac düzəlişləri bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
                return;
            }

            var tenantId = _actor.ActingScope.TenantId;
            var rows = await _useCase.ListCorrectionsAsync(
                tenantId,
                DateOnly.FromDateTime(RangeStart),
                DateOnly.FromDateTime(RangeEnd)).ConfigureAwait(true);

            Corrections.Clear();
            foreach (var r in rows) Corrections.Add(new ExportCorrectionRow(r));

            if (Corrections.Count == 0)
                StatusMessage = "Bu aralıqda düzəliş yoxdur.";
        }
        catch (Exception ex)
        {
            // Sükutla boş siyahı GÖSTƏRMİRİK: «düzəliş yoxdur» ilə «oxuya bilmədik»
            // tamamilə fərqli hallardır və ikincisi görünməsə HR səhv qərar verər.
            _log.LogError(ex, "EXPORT_CORRECTIONS_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Düzəlişlər oxunmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task RecordAsync()
    {
        if (IsBusy) return;

        if (!Guid.TryParse(EmployeeIdText.Trim(), out var employeeId))
        {
            StatusMessage = "İşçi ID-si düzgün UUID deyil.";
            return;
        }

        if (string.IsNullOrWhiteSpace(FieldCode))
        {
            StatusMessage = "Sahə kodu boş ola bilməz.";
            return;
        }

        // Bazaya getməmişdən əvvəl yoxlanır ki, istifadəçi yazdığı mətni itirməsin
        // (DB CHECK onsuz da rədd edərdi, amma səbəbi qaytarmazdı).
        if (Reason.Trim().Length < ExportPreflightUseCase.MinReasonLength)
        {
            StatusMessage = $"Səbəb ən azı {ExportPreflightUseCase.MinReasonLength} simvol olmalıdır.";
            return;
        }

        IsBusy = true;
        StatusMessage = null;
        var shouldReload = false;
        try
        {
            var result = await _useCase.RecordCorrectionAsync(
                tenantId: _actor.ActingScope.TenantId,
                actorId: _actor.ActorId,
                employeeId: employeeId,
                targetDate: DateOnly.FromDateTime(TargetDate),
                fieldCode: FieldCode.Trim(),
                oldValue: string.IsNullOrWhiteSpace(OldValue) ? null : OldValue.Trim(),
                newValue: string.IsNullOrWhiteSpace(NewValue) ? null : NewValue.Trim(),
                reason: Reason.Trim()).ConfigureAwait(true);

            StatusMessage = result.Outcome switch
            {
                ExportCorrectionOutcome.Ok => "Düzəliş yazıldı.",
                ExportCorrectionOutcome.Denied => "İcazəniz yoxdur («Export düzəlişini idarə et»).",
                ExportCorrectionOutcome.ReasonTooShort =>
                    $"Səbəb ən azı {ExportPreflightUseCase.MinReasonLength} simvol olmalıdır.",
                ExportCorrectionOutcome.UntrustedClock =>
                    "Server vaxtı etibarlı deyil — düzəliş yazılmadı.",
                _ => "Naməlum nəticə.",
            };

            if (result.Outcome == ExportCorrectionOutcome.Ok)
            {
                Reason = string.Empty;
                OldValue = string.Empty;
                NewValue = string.Empty;
                shouldReload = true;
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "EXPORT_CORRECTION_RECORD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Düzəliş yazılmadı");
        }
        finally
        {
            IsBusy = false;
        }

        // ⚠ Yenidən yükləmə `finally`-dən SONRADIR. `LoadAsync` özü `IsBusy` qapısı ilə
        // qorunur — `try` blokunun içindən çağırsaydıq (IsBusy hələ true) o, sükutla geri
        // qayıdar və istifadəçi yazdığı düzəlişi siyahıda GÖRMƏZDİ. Səhv «yazılmadı» kimi
        // görünərdi, halbuki sətir bazada olardı.
        if (shouldReload) await LoadAsync().ConfigureAwait(true);
    }
}

/// <summary>Cədvəl sətri — köhnə və yeni dəyər AYRI sütunlardadır (bax ViewModel şərhi).</summary>
public sealed class ExportCorrectionRow
{
    public ExportCorrectionRow(ExportCorrection source) => Source = source;

    public ExportCorrection Source { get; }

    public string TargetDateText => Source.TargetDate.ToString("dd.MM.yyyy");
    public string EmployeeIdText => Source.EmployeeId.ToString("D");
    public string Field => Source.Field;
    public string OldValueText => Source.OldValue ?? "—";
    public string NewValueText => Source.NewValue ?? "—";
    public string Reason => Source.Reason;
    public string CorrectedAtText => Source.CorrectedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}
