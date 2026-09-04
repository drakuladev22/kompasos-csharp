using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 (facecontrol.md) — üz təsdiqi biznes qapısı.
/// <para>
/// PIN-i ƏVƏZ ETMİR: PIN «bilirsən» sualına, üz «kimsən» sualına cavab verir.
/// Bu use case mövcud <see cref="IFaceControlService"/> portunun (RetinaFace + ArcFace +
/// MiniFASNet skeleti Infrastructure/FaceControl/) ÜZƏRİNDƏ oturur və nəticəni struktur
/// bir qərara (<see cref="FaceGateDecision"/>) çevirir. Model faylı olmadıqda port
/// <c>NotApplicable</c> qaytarır — «möhtəşəm deqradasiya» paterni: kiosk əməliyyatları
/// dayanmır, HR_Admin/CEO isə manual təsdiq qutusunda görür (bənd 5).
/// </para>
/// <para>
/// <b>Audit hər yolda:</b> ALLOWED, BLOCKED, LOCKED, MANUAL_APPROVAL_REQUIRED, DUAL_CONTROL_REQUIRED —
/// hər biri jurnala düşür (istisna udulmur). «Baxıldı, keçdi» də dərs sətridir:
/// sonrakı araşdırma «üz-təsdiqi bu vaxt işlədi» sualına burdan cavab tapır.
/// </para>
/// </summary>
public sealed class FaceControlUseCase
{
    /// <summary>Aşağı-etibar zolağının bal həddi (SPEC bənd 12) — fallback, mənbə system_limits.</summary>
    public const double DefaultLowConfidenceThreshold = 0.70;

    private readonly IFaceControlService _face;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public FaceControlUseCase(IFaceControlService face, IServerClock clock, IAuditLog audit)
    {
        _face = face;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>
    /// PIN-dən sonra çağırılan qapı.
    /// <para>
    /// Kiosk kontrolleri qərarı oxuyub davam qərar verir; MANUAL_APPROVAL_REQUIRED və
    /// DUAL_CONTROL_REQUIRED səssiz PIN-only rejim ƏMƏLƏ GƏTİRMİR — sadəcə ikinci
    /// insan qapısına yönləndirir.
    /// </para>
    /// </summary>
    public Task<FaceGateDecision> VerifyAsync(
        Guid userId, FaceGatePoint point,
        double? lowConfidenceThresholdOverride = null,
        CancellationToken ct = default)
        => VerifyAsync(TenantScope.Root, userId, point, lowConfidenceThresholdOverride, ct);

    /// <summary>
    /// FAZA 6 / Y-10 — TENANT-SCOPE-LU qapı.
    ///
    /// <para>
    /// Əvvəl bütün üz audit sətirləri <see cref="TenantScope.Root"/> ilə yazılırdı, yəni
    /// <c>tenant_id</c> NULL düşürdü: «bu kirayəçidə üz qapısı nə vaxt işləyib» sualina
    /// audit cavab VERƏ BİLMİRDİ. Etalon vektor da RLS ilə qorunan sətrdədir — scope
    /// olmadan onu oxumaq mümkün deyil.
    /// </para>
    /// </summary>
    public async Task<FaceGateDecision> VerifyAsync(
        TenantScope scope, Guid userId, FaceGatePoint point,
        double? lowConfidenceThresholdOverride = null,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"face.verify.untrusted_clock:{point}", userId, scope, ct).ConfigureAwait(false);
            return new FaceGateDecision(FaceGateOutcome.ManualApprovalRequired, 0.0, point,
                "Server saatı doğrulanmayıb — manual təsdiq axını.", now);
        }

        if (!_face.IsAvailable)
        {
            // Bənd 5 — kamera nasazlığında SESSIZ PIN-only YOX, eskalasiya.
            await _audit.WriteAsync($"face.verify.camera_unavailable:{point}", userId, scope, ct).ConfigureAwait(false);
            return new FaceGateDecision(FaceGateOutcome.ManualApprovalRequired, 0.0, point,
                "Kamera əlçatmazdır — manual təsdiq axını.", now);
        }

        var result = await _face.VerifyAsync(scope, userId, point, ct).ConfigureAwait(false);
        var lowThreshold = lowConfidenceThresholdOverride ?? DefaultLowConfidenceThreshold;

        // Bənd 12: allowed sətirdə bal aşağı-etibar zolağındadırsa nişanlanır.
        var normalizedOutcome = result.Outcome;
        if (normalizedOutcome == FaceGateOutcome.Allowed && result.Score > 0 && result.Score < lowThreshold)
            normalizedOutcome = FaceGateOutcome.AllowedLowConfidence;

        await _audit.WriteAsync(
            $"face.verify.{normalizedOutcome}:{point}:{result.Score:F3}", userId, scope, ct).ConfigureAwait(false);

        return new FaceGateDecision(normalizedOutcome, result.Score, point, result.Reason, now);
    }

    /// <summary>
    /// Qapı əməliyyatın davam edə biləcəyini bildirirmi.
    /// <see cref="FaceGateOutcome.AllowedLowConfidence"/> də davam edir (bənd 12: yalnız nişan).
    /// <see cref="FaceGateOutcome.NotApplicable"/> də davam edir — bu dəyər YALNIZ
    /// "bu işçiyə üz nəzarəti tətbiq olunmur" (enrollment yoxdur / modul söndürülüb)
    /// mənasını daşıyır.
    /// <para>
    /// <b>TƏHLÜKƏSİZLİK QEYDİ:</b> əvvəl <c>FaceVerificationService</c> ONNX modeli
    /// yüklənməyəndə də <see cref="FaceGateOutcome.NotApplicable"/> qaytarırdı və
    /// beləliklə model faylının adını dəyişmək üz nəzarətini bütövlükdə söndürürdü.
    /// Bu, MƏNBƏDƏ düzəldildi: model nasazlığı artıq
    /// <see cref="FaceGateOutcome.Blocked"/> qaytarır (fail-closed). Buradakı siyahı
    /// qəsdən dəyişməz saxlanılır ki, enroll olunmamış işçilər üçün mövcud iş axını
    /// pozulmasın.
    /// </para>
    /// <para>
    /// <b>FAZA 6 / Y-10 — «enrollment yoxdur» halı artıq GÖRÜNMƏZ deyil.</b> Əvvəl bu
    /// siyahı narahatlıq doğururdu, çünki qeydiyyatı aparacaq ekran ümumiyyətlə yox idi:
    /// HEÇ KİM qeydiyyatlı olmurdu və qapı hər kəs üçün əbədi açıq qalırdı. İndi qeydiyyat
    /// ekranı var, etalon vektor saxlanılır, möhləti keçmiş qeydiyyatsız işçilər isə
    /// <see cref="Domain.Exceptions.OverdueFaceEnrollmentRule"/> ilə menecerin
    /// «İstisnalar» siyahısına düşür. Bloklama QƏSDƏN seçilmədi — qeydiyyat self-service
    /// deyil, işçi onu özü apara bilmir və bloklama onu BAŞQASININ hərəkətsizliyinə görə
    /// cəzalandırardı (praktiki nəticəsi: səhər növbəsi açıla bilməyən mağaza).
    /// </para>
    /// </summary>
    public static bool AllowsOperation(FaceGateOutcome outcome) => outcome is
        FaceGateOutcome.Allowed or
        FaceGateOutcome.AllowedLowConfidence or
        FaceGateOutcome.NotApplicable;
}

/// <summary>Bir üz-qapısı cəhdinin nəticəsi + izləyici məlumat.</summary>
public sealed record FaceGateDecision(
    FaceGateOutcome Outcome,
    double Score,
    FaceGatePoint Point,
    string? Message,
    DateTimeOffset DecidedAt)
{
    public bool AllowsOperation => FaceControlUseCase.AllowsOperation(Outcome);
}
