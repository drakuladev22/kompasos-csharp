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
    public static readonly FaceControlPolicy Default = new(
        MatchTolerance: 0.60,
        MismatchLockoutThreshold: 3,
        DailyFailLimit: 5,
        EnrollmentFrameCount: 5,
        MinQualityThreshold: 0.60,
        RetentionMonths: 12,
        MinLivenessScore: 0.75);
}
