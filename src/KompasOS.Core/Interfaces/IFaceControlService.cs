using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Face Control (SPEC Faza 3 — 18 anti-fraud bəndi). CSHARP-3-də doldurulur.
/// FaceGateOutcome və tətbiq nöqtəsi enum-ları SPEC ilə dəqiq uyğundur.
/// </summary>
public interface IFaceControlService
{
    /// <summary>Kamera hazırlanıb tək dedicated Task-a bağlanıb.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// PIN-dən sonra çağırılan gate. NO_FACE_DETECTED sayğaca DAXİL OLMUR (bənd 3);
    /// MISMATCH ardıcıllığı `FACE_MISMATCH_LOCKOUT_THRESHOLD`-a çatanda LOCKED.
    /// </summary>
    [Obsolete("Y-10: tenant scope məcburidir — TenantScope overload-una keç " +
        "(etalon vektor per-tenant `employees` sətrindədir).")]
    Task<FaceGateResult> VerifyAsync(Guid userId, FaceGatePoint point, CancellationToken cancellationToken = default);

    /// <summary>
    /// FAZA 6 / Y-10 — TENANT-SCOPE-LU doğrulama.
    ///
    /// <para>
    /// <b>Niyə scope lazımdır:</b> etalon üz vektoru
    /// <c>kompasos.employees.face_embedding</c> sütunundadır və həmin cədvəl RLS ilə
    /// qorunur. Scope-suz oxu ya RLS-i keçə bilmir (heç nə tapmır → «qeydiyyat yoxdur»),
    /// ya da service_role ilə BÜTÜN kirayəçiləri görür. Hər ikisi qəbul edilməzdir.
    /// </para>
    ///
    /// <para>
    /// <b>Default impl köhnə yola düşür</b> — test/stub adapterləri override etməyə
    /// məcbur deyil; real adapter (<c>OnnxFaceControlService</c>) override edir.
    /// </para>
    /// </summary>
    Task<FaceGateResult> VerifyAsync(
        TenantScope scope, Guid userId, FaceGatePoint point, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return VerifyAsync(userId, point, cancellationToken);
#pragma warning restore CS0618
    }
}

/// <summary>SPEC-dəki 4 tətbiq nöqtəsi.</summary>
public enum FaceGatePoint
{
    Login = 0,
    StepA = 1,
    Step1 = 2,
    Step2 = 3
}

/// <summary>SPEC-dəki 8 nəticə.</summary>
public enum FaceGateOutcome
{
    Allowed = 0,
    AllowedLowConfidence = 1,
    Retry = 2,
    Blocked = 3,
    Locked = 4,
    ManualApprovalRequired = 5,
    DualControlRequired = 6,
    NotApplicable = 7
}

public sealed record FaceGateResult(FaceGateOutcome Outcome, double Score, string? Reason);
