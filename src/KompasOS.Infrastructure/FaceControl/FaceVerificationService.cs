using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// SPEC Faza 3 FAZA 2 — doğrulama axını.
/// Anti-fraud bəndlərinin əməliyyat mərkəzi: cross-check, MISMATCH sayğacı, gün-limiti,
/// self-service qadağası (bənd 1), NO_FACE sayğaca DAXİL EDILMİR (bənd 3).
/// </summary>
public sealed class FaceVerificationService
{
    private readonly CameraManager _camera;
    private readonly FaceEncoder _encoder;
    private readonly AntiSpoofingService _antiSpoofing;
    private readonly IFaceState _state;
    private readonly IAuditLog _audit;
    private readonly FaceControlPolicy _policy;
    private readonly bool _policyPinned;
    private readonly ISystemLimits? _limits;
    private static readonly TimeSpan PolicyCacheDuration = TimeSpan.FromMinutes(5);
    private FaceControlPolicy? _cached;
    private DateTimeOffset _cachedAt;
    private readonly ILogger<FaceVerificationService> _log;

    public FaceVerificationService(
        CameraManager camera,
        FaceEncoder encoder,
        AntiSpoofingService antiSpoofing,
        IFaceState state,
        IAuditLog audit,
        ILogger<FaceVerificationService> log,
        FaceControlPolicy? policy = null,
        ISystemLimits? limits = null)
    {
        _limits = limits;
        _camera = camera;
        _encoder = encoder;
        _antiSpoofing = antiSpoofing;
        _state = state;
        _audit = audit;
        _log = log;
        _policy = policy ?? FaceControlPolicy.Default;
        _policyPinned = policy is not null;
    }

    /// <summary>
    /// Hədləri <c>system_limits</c>-dən oxuyur və qısa müddət keşləyir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> konstruktor parametri opsional idi, DI isə heç vaxt policy
    /// vermirdi — yəni doqquz <c>FACE_*</c> Root açarının HEÇ BİRİ oxunmurdu və qərar
    /// yolu (uyğunluq həddi, kilid sayı, canlılıq balı) həmişə sabit dəyərlərlə işləyirdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə keş:</b> üz yoxlaması saniyələr içində dəfələrlə çağırılır; hər dəfə yeddi
    /// açarı DB-dən oxumaq yoxlamanın özündən uzun çəkərdi.
    /// </para>
    /// </summary>
    private async ValueTask<FaceControlPolicy> ResolvePolicyAsync(TenantScope scope, CancellationToken ct)
    {
        // Açıq şəkildə policy verilibsə (test/xüsusi qurğu) ona toxunmuruq.
        if (_policyPinned || _limits is null) return _policy;

        var now = DateTimeOffset.UtcNow;
        if (_cached is not null && _cachedAt + PolicyCacheDuration > now) return _cached;

        try
        {
            _cached = await FaceControlPolicy.LoadAsync(_limits, scope, ct).ConfigureAwait(false);
            _cachedAt = now;
            return _cached;
        }
        catch (Exception ex)
        {
            // Limit oxunmadısa üz qapısı BAĞLANMAMALIDIR — fallback işləyir, səbəb loglanır.
            _log.LogWarning(ex, "FACE_POLICY_LOAD_FAILED — defolt hədlər tətbiq olunur.");
            return _policy;
        }
    }

    /// <param name="scope">
    /// FAZA 6 / Y-10 — etalon vektor və kilid sayğacları RLS ilə qorunan `employees`
    /// sətrindədir; scope-suz oxu ya heç nə tapmır, ya da bütün kirayəçiləri görür.
    /// </param>
    public async Task<FaceGateResult> VerifyAsync(
        TenantScope scope, Guid employeeId, FaceGatePoint point, CancellationToken cancellationToken = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        // TƏHLÜKƏSİZLİK FIX: əvvəl burada `NotApplicable` qaytarılırdı və
        // `FaceControlUseCase.AllowsOperation` onu İCAZƏ sayırdı. Nəticədə
        // `arcface_r100.onnx` faylının adını dəyişmək (və ya modelin yüklənməməsi)
        // üz nəzarətini BÜTÖVLÜKDƏ söndürürdü — heç bir xəbərdarlıq olmadan.
        //
        // `NotApplicable` semantikası "bu işçiyə üz nəzarəti tətbiq olunmur"
        // (enrollment yoxdur — aşağıda) deməkdir; model yüklənməməsi isə SİSTEM
        // NASAZLIĞIDIR və fail-closed olmalıdır.
        if (!_encoder.IsReady)
        {
            await _audit.WriteAsync($"face.{point}.models_unavailable", employeeId, scope, cancellationToken).ConfigureAwait(false);
            _log.LogCritical(
                "FACE_MODELS_UNAVAILABLE point={Point} employee={Emp} — ONNX modelləri yüklənməyib; " +
                "üz nəzarəti fail-closed rejimdədir (giriş bloklanır). Assets/models qovluğunu yoxla.",
                point, employeeId);
            return new FaceGateResult(FaceGateOutcome.Blocked, 0, "Üz tanıma modelləri əlçatan deyil — giriş bloklandı.");
        }

        // Bənd 15: cari face_locked_until yoxlanır
        var policy = await ResolvePolicyAsync(scope, cancellationToken).ConfigureAwait(false);
        var s = await _state.GetAsync(scope, employeeId, cancellationToken).ConfigureAwait(false);
        if (s.LockedUntilUtc is DateTimeOffset until && until > DateTimeOffset.UtcNow)
        {
            return new FaceGateResult(FaceGateOutcome.Locked, 0, $"Kilidli — {until:HH:mm}-dək.");
        }
        if (s.DailyFailCount >= policy.DailyFailLimit)
        {
            return new FaceGateResult(FaceGateOutcome.ManualApprovalRequired, 0, "Gündəlik limit aşıldı.");
        }

        // Kadr topla (3-kadr ortalama doğrulama üçün)
        var frames = new List<CameraFrame>();
        for (var i = 0; i < 3; i++)
        {
            var f = await _camera.CaptureAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            if (f is null) return new FaceGateResult(FaceGateOutcome.Retry, 0, "Kadr alınmadı.");
            frames.Add(f);
        }

        // Bənd 12: liveness
        var liveness = _antiSpoofing.ScoreSequence(frames);
        if (liveness < policy.MinLivenessScore)
        {
            await _audit.WriteAsync($"face.{point}.liveness_failed", employeeId, scope, cancellationToken).ConfigureAwait(false);
            return new FaceGateResult(FaceGateOutcome.Blocked, liveness, "Liveness aşağı.");
        }

        // Embedding çıxar
        float[]? probe = null;
        foreach (var f in frames)
        {
            var e = _encoder.Encode(f);
            if (e is not null) { probe = e; break; }
        }
        if (probe is null)
        {
            // Bənd 3: NO_FACE_DETECTED sayğaca DAXİL EDILMİR
            return new FaceGateResult(FaceGateOutcome.Retry, 0, "Üz aşkarlanmadı (sayğaca daxil olmur).");
        }

        var reference = await _state.GetReferenceEmbeddingAsync(scope, employeeId, cancellationToken).ConfigureAwait(false);
        if (reference is null)
        {
            return new FaceGateResult(FaceGateOutcome.NotApplicable, 0, "Reference embedding yoxdur — enrollment lazımdır.");
        }

        var similarity = FaceEncoder.CosineSimilarity(probe, reference);
        if (similarity >= policy.MatchTolerance)
        {
            await _state.OnMatchAsync(scope, employeeId, similarity, cancellationToken).ConfigureAwait(false);
            await _audit.WriteAsync($"face.{point}.matched", employeeId, scope, cancellationToken).ConfigureAwait(false);
            return new FaceGateResult(FaceGateOutcome.Allowed, similarity, null);
        }

        // MISMATCH — sayğac artır, kilid həddi çatdıqda LOCKED
        var newMismatch = await _state.OnMismatchAsync(scope, employeeId, similarity, cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync($"face.{point}.mismatch:{newMismatch}", employeeId, scope, cancellationToken).ConfigureAwait(false);
        if (newMismatch >= policy.MismatchLockoutThreshold)
        {
            return new FaceGateResult(FaceGateOutcome.Locked, similarity, "Kilidlər həddi çatdı.");
        }
        return new FaceGateResult(FaceGateOutcome.Retry, similarity, $"Uyğunluq həddi altında ({similarity:F3}).");
    }
}

/// <summary>
/// <c>kompasos.employees</c>-də saxlanan üz-vəziyyəti (mismatch sayğacı, kilid müddəti,
/// AES-256-GCM ilə şifrələnmiş <c>face_embedding</c>).
/// </summary>
public interface IFaceState
{
    Task<FaceStateSnapshot> GetAsync(Guid employeeId, CancellationToken cancellationToken = default);
    Task<float[]?> GetReferenceEmbeddingAsync(Guid employeeId, CancellationToken cancellationToken = default);
    Task OnMatchAsync(Guid employeeId, double similarity, CancellationToken cancellationToken = default);
    Task<int> OnMismatchAsync(Guid employeeId, double similarity, CancellationToken cancellationToken = default);

    // ── FAZA 6 / Y-10: TENANT-SCOPE-LU yol ──────────────────────────────────────────
    // Etalon vektor və kilid sayğacları RLS ilə qorunan `employees` sətrindədir; scope-suz
    // oxu ya heç nə tapmır, ya da bütün kirayəçiləri görür. Default impl-lər köhnə yola
    // düşür ki, in-memory/test adapterləri override etməyə məcbur olmasın.

    Task<FaceStateSnapshot> GetAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
        => GetAsync(employeeId, ct);

    Task<float[]?> GetReferenceEmbeddingAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
        => GetReferenceEmbeddingAsync(employeeId, ct);

    Task OnMatchAsync(TenantScope scope, Guid employeeId, double similarity, CancellationToken ct = default)
        => OnMatchAsync(employeeId, similarity, ct);

    Task<int> OnMismatchAsync(TenantScope scope, Guid employeeId, double similarity, CancellationToken ct = default)
        => OnMismatchAsync(employeeId, similarity, ct);
}

public sealed record FaceStateSnapshot(int ConsecutiveMismatches, int DailyFailCount, DateTimeOffset? LockedUntilUtc);
