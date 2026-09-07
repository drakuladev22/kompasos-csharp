using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 3 — 18 anti-fraud bəndindən çıxarılan ədədi hədlər.
/// Faktiki dəyərlər <c>system_limits</c>-dən oxunur; aşağıdakılar SPEC defoltlarıdır.
/// </summary>
public sealed record FaceControlPolicy(
    double MatchTolerance,        // FACE_MATCH_TOLERANCE = 0.60
    int MismatchLockoutThreshold, // FACE_MISMATCH_LOCKOUT_THRESHOLD = 3
    int DailyFailLimit,           // face_daily_fail_limit = 5
    int EnrollmentFrameCount,     // SPEC: 5-kadr ortalama
    double MinQualityThreshold,   // face_quality_threshold = 0.60
    int RetentionMonths,          // FACE_VERIFICATION_LOG_RETENTION_MONTHS = 12
    double MinLivenessScore)      // anti-spoofing minimum
{
    /// <summary>
    /// <b>FALLBACK</b> — həqiqi mənbə <c>system_limits</c>-dir (bax <see cref="LoadAsync"/>).
    /// Dəyərlər <see cref="DefaultLimits"/> ilə HƏRFİ-HƏRFİNƏ üst-üstə düşür; fərq olsaydı
    /// «Defolta qaytar» düyməsi kodun işlətdiyindən BAŞQA dəyər yazardı.
    /// </summary>
    public static readonly FaceControlPolicy Default = new(
        MatchTolerance: 0.60,
        MismatchLockoutThreshold: 3,
        DailyFailLimit: 5,
        EnrollmentFrameCount: 5,
        MinQualityThreshold: 0.50,
        RetentionMonths: 12,
        MinLivenessScore: 0.75);

    /// <summary>
    /// Hədləri <c>system_limits</c>-dən oxuyur.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> doqquz <c>FACE_*</c> açarı <see cref="DefaultLimits"/>-də vardı,
    /// lakin HEÇ BİRİNİ oxuyan kod yox idi — siniflər həmişə <see cref="Default"/> işlədirdi.
    /// Yəni Root paneldən üz-tanıma həssaslığını dəyişmək MÜMKÜN DEYİLDİ: operator dəyəri
    /// yazırdı, qərar yolu isə köhnə sabiti işlədirdi.
    /// </para>
    /// </summary>
    public static async ValueTask<FaceControlPolicy> LoadAsync(
        ISystemLimits limits, TenantScope tenantScope, CancellationToken ct = default)
    {
        if (limits is null) throw new ArgumentNullException(nameof(limits));
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var tolerance = await limits.GetDecimalAsync(tenantScope, SystemLimitKey.FaceMatchTolerance, ct).ConfigureAwait(false);
        var lockout = await limits.GetIntAsync(tenantScope, SystemLimitKey.FaceMismatchLockoutThreshold, ct).ConfigureAwait(false);
        var dailyFail = await limits.GetIntAsync(tenantScope, SystemLimitKey.FaceDailyFailLimit, ct).ConfigureAwait(false);
        var frames = await limits.GetIntAsync(tenantScope, SystemLimitKey.FaceEnrollmentFrameCount, ct).ConfigureAwait(false);
        var quality = await limits.GetDecimalAsync(tenantScope, SystemLimitKey.FaceEnrollmentMinQuality, ct).ConfigureAwait(false);
        var retention = await limits.GetIntAsync(tenantScope, SystemLimitKey.FaceVerificationLogRetentionMonths, ct).ConfigureAwait(false);
        var liveness = await limits.GetDecimalAsync(tenantScope, SystemLimitKey.FaceMinLivenessScore, ct).ConfigureAwait(false);

        return From(tolerance, lockout, dailyFail, frames, quality, retention, liveness);
    }

    /// <summary>
    /// Xam dəyərləri TƏHLÜKƏSİZ aralığa sıxır.
    ///
    /// <para>
    /// <b>Niyə clamp:</b> <c>MatchTolerance = 0</c> yazılsaydı HƏR ÜZ uyğun sayılardı —
    /// yəni bir səhv rəqəm üz-tanımanı tamamilə söndürərdi və bunu heç kim hiss etməzdi.
    /// Sıfır/mənfi dəyərlər üçün fallback tətbiq olunur, sərhədlər isə kəsilir.
    /// </para>
    /// </summary>
    public static FaceControlPolicy From(
        decimal tolerance, int lockoutThreshold, int dailyFailLimit,
        int frameCount, decimal minQuality, int retentionMonths, decimal minLiveness)
    {
        static double Clamp(decimal raw, double fallback, double min, double max)
        {
            var v = (double)raw;
            return v <= 0 ? fallback : Math.Clamp(v, min, max);
        }

        static int ClampInt(int raw, int fallback, int min, int max) =>
            raw <= 0 ? fallback : Math.Clamp(raw, min, max);

        return new FaceControlPolicy(
            MatchTolerance: Clamp(tolerance, Default.MatchTolerance, 0.30, 0.99),
            MismatchLockoutThreshold: ClampInt(lockoutThreshold, Default.MismatchLockoutThreshold, 1, 20),
            DailyFailLimit: ClampInt(dailyFailLimit, Default.DailyFailLimit, 1, 50),
            EnrollmentFrameCount: ClampInt(frameCount, Default.EnrollmentFrameCount, 1, 20),
            MinQualityThreshold: Clamp(minQuality, Default.MinQualityThreshold, 0.10, 0.99),
            RetentionMonths: ClampInt(retentionMonths, Default.RetentionMonths, 1, 120),
            MinLivenessScore: Clamp(minLiveness, Default.MinLivenessScore, 0.10, 0.99));
    }
}
