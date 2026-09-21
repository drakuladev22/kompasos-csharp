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

    // ═══════════ CANLI ÖNBAXIŞ VƏ TƏSDİQ (2026-09-21) ═══════════
    //
    // NƏ SINMIŞDI. Ekran kameranı GÖSTƏRMİRDİ. Operator «Qeydiyyata sal» basırdı, arxa
    // planda beş kadr götürülür və vektor DƏRHAL bazaya yazılırdı. Nəticədə:
    //   • kameranı hədəfləmək mümkün deyildi (işçi kadra düşür, yoxsa yox — bilinmirdi);
    //   • KİMİN üzünün yazıldığı heç vaxt görünmürdü.
    // Etalon vektor geri qaytarıla bilmir; səhv yalnız aylar sonra, həmin adam giriş edə
    // bilməyəndə üzə çıxardı.
    //
    // İndi axın iki fazalıdır: kadr al → OPERATOR GÖRÜR → təsdiqlə.

    /// <summary>Kameranın canlı görüntüsü — hədəfləmək üçün.</summary>
    [ObservableProperty] private System.Windows.Media.Imaging.BitmapSource? _livePreview;

    /// <summary>Vektorun çıxarıldığı kadr — təsdiq ekranında göstərilir.</summary>
    [ObservableProperty] private System.Windows.Media.Imaging.BitmapSource? _capturedFrame;

    /// <summary>Təsdiq gözlənilir: kadr alınıb, hələ YAZILMAYIB.</summary>
    [ObservableProperty] private bool _isAwaitingConfirmation;

    /// <summary>Təsdiq ekranındakı izah — kimin üzü, hansı canlılıq balı.</summary>
    [ObservableProperty] private string? _confirmationPrompt;

    /// <summary>Təsdiqə qədər saxlanılan vektor. Ləğv ediləndə İTİR — yazılmır.</summary>
    private float[]? _pendingEmbedding;

    private CancellationTokenSource? _previewLoop;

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
    /// İşçi dəyişdi — gözləyən kadr ATILIR.
    ///
    /// <para>
    /// Bu olmasaydı operator A üçün kadr alıb, siyahıda B-ni seçib «Təsdiqlə» basa
    /// bilərdi: B-nin sətrinə A-nın üzü yazılardı və bunu heç nə göstərməzdi.
    /// </para>
    /// </summary>
    partial void OnSelectedChanged(FaceEnrollmentRow? value)
    {
        if (IsAwaitingConfirmation) DiscardPending();
    }

    /// <summary>
    /// «Görmək = səlahiyyət». Marşrut qapısı da EYNİ flag-dədir
    /// (<c>ShellViewModel.RefreshNavItems</c>) — ikisi ayrılsa <c>MenuRouteParityTests</c> sınar.
    /// </summary>
    public bool CanEnroll => _actor.HasPermission(Permission.CanManageEmployees);

    /// <param name="camera">
    /// Canlı önbaxış mənbəyi. <b>Nullable</b>: testlər və kamerasız quraşdırmalar üçün —
    /// önbaxış olmasa ekran işləməyə davam edir, sadəcə görüntü göstərmir.
    /// </param>
    public FaceEnrollmentViewModel(
        FaceEnrollmentUseCase useCase,
        IFaceEnrollmentDirectory directory,
        IFaceCaptureService capture,
        ICurrentActorContext actor,
        ILogger<FaceEnrollmentViewModel> log,
        KompasOS.Infrastructure.FaceControl.CameraManager? camera = null)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _camera = camera;
    }

    private readonly KompasOS.Infrastructure.FaceControl.CameraManager? _camera;

    /// <summary>
    /// Canlı önbaxışı başladır. Ekran açılanda çağırılır.
    ///
    /// <para>
    /// <b>Niyə dövrə, hadisə abunəsi deyil:</b> <c>CameraManager</c> kadrı ÇƏKMƏ (pull)
    /// modeli ilə verir — <c>CaptureAsync</c>. Abunə modeli olsaydı, ekran bağlananda
    /// abunəni götürməyi unutmaq kadr axınını əbədi işlək saxlayardı.
    /// </para>
    ///
    /// <para>
    /// <b>Qeydiyyat zamanı önbaxış DAYANDIRILIR</b> (bax <see cref="CaptureAsync"/>):
    /// ikisi eyni kadr növbəsindən oxuyur və paralel işləsəydilər önbaxış qeydiyyatın
    /// kadrlarını oğurlayar, toplama isə «kamera taymautu» ilə sınardı.
    /// </para>
    /// </summary>
    public void StartPreview()
    {
        if (_camera is null || _previewLoop is not null) return;

        var cts = new CancellationTokenSource();
        _previewLoop = cts;
        _ = PreviewLoopAsync(cts.Token);
    }

    /// <summary>Önbaxışı dayandırır — ekran bağlananda MÜTLƏQ çağırılır.</summary>
    public void StopPreview()
    {
        var cts = _previewLoop;
        _previewLoop = null;
        if (cts is null) return;

        try { cts.Cancel(); } catch (ObjectDisposedException) { /* artıq bağlanıb */ }
        cts.Dispose();
        LivePreview = null;
    }

    private async Task PreviewLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Qeydiyyat gedirsə kadra toxunmuruq — növbə onundur.
                if (IsBusy)
                {
                    await Task.Delay(200, ct).ConfigureAwait(true);
                    continue;
                }

                var frame = await _camera!
                    .CaptureAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(true);

                if (frame is not null) LivePreview = ToBitmap(frame.Width, frame.Height, frame.Bgra);

                // ~6 kadr/saniyə: hədəfləmək üçün kifayət, UI axınına yük praktik olaraq yoxdur.
                await Task.Delay(150, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                // Önbaxış BƏZƏKDİR — sınsa qeydiyyat axını dayanmamalıdır.
                _log.LogDebug(ex, "FACE_PREVIEW_FRAME_FAILED");
                try { await Task.Delay(1000, ct).ConfigureAwait(true); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>
    /// BGRA8 xam kadr → WPF şəkli. <c>Freeze</c> vacibdir: şəkil fon axınında yaradıla və
    /// UI axınında göstərilə bilsin (dondurulmamış <c>BitmapSource</c> sahibkar axına
    /// bağlıdır və başqa axından istifadə istisna atır).
    /// </summary>
    private static System.Windows.Media.Imaging.BitmapSource ToBitmap(int width, int height, byte[] bgra)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(
            width, height, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null, bgra, width * 4);
        bmp.Freeze();
        return bmp;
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

    /// <summary>
    /// <b>FAZA 1 — «Kadr al».</b> Kamera kadr toplayır, vektor hesablanır, LAKİN HEÇ NƏ
    /// YAZILMIR. Operator kadrı görüb təsdiqləməlidir.
    ///
    /// <para>
    /// Əvvəl bu düymə kadrı toplayıb DƏRHAL bazaya yazırdı və operator nə kameranı,
    /// nə də yazılan üzü görürdü (bax sinifdəki «CANLI ÖNBAXIŞ VƏ TƏSDİQ» şərhi).
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task CaptureAsync()
    {
        if (IsBusy) return;

        var row = Selected;
        if (row is null) { StatusMessage = "Əvvəlcə işçi seçin."; return; }

        // Səlahiyyət RUNTIME-də də yoxlanılır (use case özü də yoxlayır) — menyu qapısından
        // sonra fərdi DENY override ekran açıq qalarkən qüvvəyə minə bilər.
        if (!CanEnroll) { StatusMessage = "Bu əməliyyat üçün səlahiyyətiniz yoxdur."; return; }

        DiscardPending();
        IsBusy = true;
        StatusMessage = "Kameraya baxın — kadrlar toplanır…";
        try
        {
            var preview = await _useCase.CaptureForReviewAsync(
                _actor.ActingScope, _actor.CurrentStoreScope,
                _actor.ActorId, row.Employee.EmployeeId, row.Employee.StoreId,
                AllowReEnrollment).ConfigureAwait(true);

            if (!preview.CanConfirm)
            {
                StatusMessage = preview.Result.Outcome switch
                {
                    FaceEnrollmentOutcome.AlreadyEnrolled =>
                        "Bu işçinin qeydiyyatı artıq var — üstündən yazmaq üçün «Yenidən qeydiyyat»ı işarələyin.",
                    _ => preview.Result.Message ?? $"Nəticə: {preview.Result.Outcome}",
                };
                return;
            }

            _pendingEmbedding = preview.Embedding;
            CapturedFrame = preview.Snapshot is { } snap
                ? ToBitmap(snap.Width, snap.Height, snap.Bgra)
                : null;

            IsAwaitingConfirmation = true;
            ConfirmationPrompt =
                $"{row.Employee.FullName} — kadr alındı (canlılıq {preview.LivenessScore:P0}). "
                + "Şəkil bu işçiyə aiddirsə «Təsdiqlə və yadda saxla» basın; "
                + "əks halda «Ləğv et» — heç nə yazılmayacaq.";
            StatusMessage = null;
        }
        catch (StoreScopeViolationException)
        {
            StatusMessage = "Bu işçi sizin mağazanıza aid deyil.";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "FACE_CAPTURE_FAILED employee={Emp}", row.Employee.EmployeeId);
            // BAŞLIQ NEYTRALDIR. Əvvəl «Kadr alınmadı» yazılırdı — yəni HƏR nasazlıq
            // kameraya yazılırdı. Sahib məhz belə bir hal bildirdi: səbəb işçinin filiala
            // bağlı olmaması idi, ekran isə kameranı günahlandırırdı və adam olmayan
            // problemi axtarırdı. Kamera nasazlığının ÖZ yolu var
            // (`FaceEnrollmentOutcome.CaptureFailed` → yuxarıdakı `CanConfirm` budağı).
            StatusMessage = UserFacingError.Describe(ex, "Üz qeydiyyatı alınmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// <b>FAZA 2 — «Təsdiqlə və yadda saxla».</b> Vektor indi yazılır.
    /// Qapılar use-case-də YENİDƏN yoxlanılır (bax <c>ConfirmEnrollmentAsync</c>).
    /// </summary>
    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (IsBusy) return;

        var row = Selected;
        if (row is null || _pendingEmbedding is null)
        {
            StatusMessage = "Təsdiqləməli kadr yoxdur — əvvəlcə «Kadr al».";
            return;
        }

        IsBusy = true;
        string? resultMessage;
        try
        {
            var result = await _useCase.ConfirmEnrollmentAsync(
                _actor.ActingScope, _actor.CurrentStoreScope,
                _actor.ActorId, row.Employee.EmployeeId, row.Employee.StoreId,
                _pendingEmbedding, AllowReEnrollment).ConfigureAwait(true);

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
            DiscardPending();
        }

        // Nəticə mətni LOKAL saxlanılır: `LoadAsync` `StatusMessage`-i sıfırlayır, ona görə
        // birbaşa xassəyə yazsaydıq operator nəticəni heç vaxt görməzdi.
        await LoadAsync().ConfigureAwait(true);
        StatusMessage = resultMessage;
    }

    /// <summary>
    /// «Ləğv et» — tutulmuş kadr ATILIR, heç nə yazılmır.
    ///
    /// <para>
    /// Vektorun yaddaşda qalması təhlükə deyil, lakin ekranda «təsdiq gözlənilir»
    /// vəziyyəti qalsaydı operator növbəti işçini seçib KÖHNƏ kadrı təsdiqləyə bilərdi —
    /// yəni səhv adama başqasının üzü yazılardı.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void Discard()
    {
        DiscardPending();
        StatusMessage = "Kadr ləğv edildi — heç nə yazılmadı.";
    }

    private void DiscardPending()
    {
        _pendingEmbedding = null;
        CapturedFrame = null;
        IsAwaitingConfirmation = false;
        ConfirmationPrompt = null;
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
