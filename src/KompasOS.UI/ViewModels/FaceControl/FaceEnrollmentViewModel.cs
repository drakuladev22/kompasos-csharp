using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.FaceControl;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı idarəetmə ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> üz nəzarəti faktiki olaraq MÖVCUD DEYİLDİ. Kadr toplama servisi,
/// ONNX modelləri, anti-spoofing və doğrulama axını Infrastructure-də tam yazılmışdı —
/// lakin qeydiyyatı APARACAQ ekran yox idi, nəticə HEÇ YERƏ yazılmırdı və
/// <c>FACE_ENROLLMENT_GRACE_DAYS</c> Root açarı heç bir kod tərəfindən oxunmurdu.
/// Yəni heç bir işçinin etalon vektoru yox idi və üz qapısı hər kəs üçün əbədi
/// «tətbiq olunmur» qaytarırdı.
/// </para>
///
/// <para>
/// <b>Möhlət sayğacı BURADA hesablanmır</b> — <see cref="FaceEnrollmentUseCase.GraceForAsync"/>
/// oxunur. Ekranda hesablasaydıq eyni qayda iki yerdə yaşayardı (digəri
/// <see cref="Core.Domain.Exceptions.OverdueFaceEnrollmentRule"/>-da) və Root dəyəri
/// dəyişəndə ekranda «3 gün qalıb» yazılarkən istisna ARTIQ yaranmış olardı.
/// </para>
///
/// <para>
/// <b>Möhlətin bitməsi heç nəyi BLOKLAMIR</b> — qeydiyyat self-service deyil, işçi onu
/// özü apara bilmir. Gecikmə yalnız siyahıda qırmızı işarə kimi görünür və gecə dövrəsində
/// menecerin «İstisnalar» siyahısına düşür.
/// </para>
/// </summary>
public partial class FaceEnrollmentViewModel : ObservableObject
{
    private readonly FaceEnrollmentUseCase _useCase;
    private readonly IFaceEnrollmentDirectory _directory;
    private readonly IFaceCaptureService _capture;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<FaceEnrollmentViewModel> _log;

    public ObservableCollection<FaceEnrollmentRow> Unenrolled { get; } = new();
    public ObservableCollection<EnrolledEmployee> Enrolled { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private FaceEnrollmentRow? _selected;

    /// <summary>Mövcud qeydiyyatın üstündən yazmağa açıq razılıq — defolt SÖNÜLÜDÜR.</summary>
    [ObservableProperty] private bool _allowReEnrollment;

    /// <summary>
    /// Kamera və ONNX modelləri hazırdırmı. Hazır deyilsə düymə basmaq mənasızdır və
    /// səbəb açıq yazılır — «alınmadı» mesajı operatoru kameranı yoxlamağa göndərərdi.
    /// </summary>
    public bool IsCaptureReady => _capture.IsReady;

    /// <summary>
    /// Düymənin aktivliyi. İki şərt XAML-də <c>MultiBinding</c> ilə birləşdirilmir — şərt
    /// ViewModel-də TƏK yerdə saxlanılır ki, test onu birbaşa yoxlaya bilsin.
    /// </summary>
    public bool CanStartEnrollment => !IsBusy && IsCaptureReady;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanStartEnrollment));

    /// <summary>
    /// «Görmək = səlahiyyət». Marşrut qapısı da EYNİ flag-dədir
    /// (<c>ShellViewModel.RefreshNavItems</c>) — ikisi ayrılsa <c>MenuRouteParityTests</c> sınar.
    /// </summary>
    public bool CanEnroll => _actor.HasPermission(Permission.CanManageEmployees);

    public FaceEnrollmentViewModel(
        FaceEnrollmentUseCase useCase,
        IFaceEnrollmentDirectory directory,
        IFaceCaptureService capture,
        ICurrentActorContext actor,
        ILogger<FaceEnrollmentViewModel> log)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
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
            var scope = _actor.ActingScope;
            var today = DateOnly.FromDateTime(DateTime.Today);

            // Kəsim VERİLMİR: ekran BÜTÜN qeydiyyatsızları göstərir, təkcə gecikmişləri yox.
            // Möhləti keçməmiş işçini gizlətsəydik, admin görüşü PLANLAYA bilməzdi —
            // qeydiyyat üçün onsuz da iki nəfər lazımdır.
            var people = await _directory.ListUnenrolledAsync(scope).ConfigureAwait(true);

            var rows = new List<FaceEnrollmentRow>(people.Count);
            foreach (var p in people)
            {
                var grace = await _useCase.GraceForAsync(scope, p.HireDate, today).ConfigureAwait(true);
                rows.Add(new FaceEnrollmentRow(p, grace));
            }

            Unenrolled.Clear();
            foreach (var r in rows) Unenrolled.Add(r);
            Selected = null;

            Enrolled.Clear();
            foreach (var e in await _directory.ListEnrolledAsync(scope).ConfigureAwait(true))
                Enrolled.Add(e);

            if (!IsCaptureReady)
                StatusMessage = "Kamera və ya ONNX modelləri hazır deyil — qeydiyyat aparıla bilməz.";
            else if (Unenrolled.Count == 0)
                StatusMessage = "Bütün aktiv işçilərin üz qeydiyyatı var.";
        }
        catch (Exception ex)
        {
            // Sükutla boş siyahı GÖSTƏRMİRİK: boş siyahı «hamının qeydiyyatı var» kimi
            // oxunur və üz nəzarətinin faktiki söndüyünü gizlədərdi — Y-10-un ilk növbədə
            // görünməz qalmasının səbəbi məhz bu idi.
            _log.LogError(ex, "FACE_ENROLLMENT_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Siyahı oxunmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task EnrollAsync()
    {
        if (IsBusy) return;

        var row = Selected;
        if (row is null) { StatusMessage = "Əvvəlcə işçi seçin."; return; }

        // Səlahiyyət RUNTIME-də də yoxlanılır (use case özü də yoxlayır) — menyu qapısından
        // sonra fərdi DENY override ekran açıq qalarkən qüvvəyə minə bilər.
        if (!CanEnroll) { StatusMessage = "Bu əməliyyat üçün səlahiyyətiniz yoxdur."; return; }

        IsBusy = true;
        StatusMessage = "Kameraya baxın — kadrlar toplanır…";
        string? resultMessage;
        try
        {
            var result = await _useCase.EnrollAsync(
                _actor.ActingScope, _actor.CurrentStoreScope,
                _actor.ActorId, row.Employee.EmployeeId, row.Employee.StoreId,
                AllowReEnrollment).ConfigureAwait(true);

            resultMessage = result.Outcome switch
            {
                FaceEnrollmentOutcome.Ok => $"{row.Employee.FullName} — üz qeydiyyatı tamamlandı.",
                FaceEnrollmentOutcome.AlreadyEnrolled =>
                    "Bu işçinin qeydiyyatı artıq var — üstündən yazmaq üçün «Yenidən qeydiyyat»ı işarələyin.",
                _ => result.Message ?? $"Nəticə: {result.Outcome}",
            };
        }
        catch (StoreScopeViolationException)
        {
            resultMessage = "Bu işçi sizin mağazanıza aid deyil.";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "FACE_ENROLLMENT_FAILED employee={Emp}", row.Employee.EmployeeId);
            resultMessage = UserFacingError.Describe(ex, "Qeydiyyat alınmadı");
        }
        finally
        {
            IsBusy = false;
        }

        // Nəticə mətni LOKAL saxlanılır: `LoadAsync` `StatusMessage`-i sıfırlayır, ona görə
        // birbaşa xassəyə yazsaydıq operator nəticəni heç vaxt görməzdi.
        await LoadAsync().ConfigureAwait(true);
        StatusMessage = resultMessage;
    }
}

/// <summary>
/// Bir qeydiyyatsız işçi + möhlət mənzərəsi.
/// </summary>
public sealed class FaceEnrollmentRow
{
    public FaceEnrollmentRow(UnenrolledEmployee employee, FaceEnrollmentGrace grace)
    {
        Employee = employee;
        Grace = grace;
    }

    public UnenrolledEmployee Employee { get; }
    public FaceEnrollmentGrace Grace { get; }

    public string FullName => Employee.FullName;

    public string HireDateText => Employee.HireDate is { } d ? d.ToString("dd.MM.yyyy") : "—";

    /// <summary>
    /// Möhlət sütunu. Son tarix hesablanmayıbsa «—» yazılır, «0 gün qalıb» YOX:
    /// uydurma son tarix operatoru olmayan bir gecikməni qovmağa göndərərdi.
    /// </summary>
    public string DeadlineText => Grace.Deadline is null
        ? "—"
        : Grace.IsOverdue
            ? $"{-Grace.DaysLeft} gün GECİKİB ({Grace.Deadline:dd.MM.yyyy})"
            : $"{Grace.DaysLeft} gün qalıb ({Grace.Deadline:dd.MM.yyyy})";

    public bool IsOverdue => Grace.IsOverdue;
}
