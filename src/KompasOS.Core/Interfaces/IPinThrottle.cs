using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Throttle sayğacının MƏNASI — hansı Root parametrlərinin tətbiq olunacağını təyin edir.
///
/// <para>
/// <b>Niyə ayrılıq lazım oldu (Y-35 qalığı):</b> <see cref="IPinThrottle"/> infrastrukturu
/// iki tamamilə fərqli qapıda təkrar istifadə olunur — kiosk terminalının PIN sayğacı və
/// admin panelinin PAROL sayğacı. Terminal limitləri
/// (<c>KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS</c>, defolt 20) qəsdən yumşaqdır, çünki bir
/// mağazada onlarla işçi eyni terminalda PIN yazır və sərt hədd xidmətdən imtinaya çevrilir.
/// Həmin dəyəri parol login-inə də tətbiq etsəydik, Root «kiosk PIN» adlı parametri
/// dəyişəndə ADMIN PAROL qapısı sükutla dəyişərdi — istifadəçinin gözləyə bilməyəcəyi
/// gizli bağlılıq.
/// </para>
/// </summary>
public enum PinThrottleKind
{
    /// <summary>
    /// Kiosk terminalının PIN sayğacı — <c>KIOSK_STORE_PIN_*</c> parametrləri ilə idarə olunur.
    /// </summary>
    KioskTerminalPin = 0,

    /// <summary>
    /// Admin panelinin parol sayğacı — Root parametrinə BAĞLANMIR, sabit sərt hədd saxlayır
    /// (5 cəhd / 15 dəqiqə). Parol üçün ayrıca Root açarı SPEC-də yoxdur və yenisini uydurmuruq.
    /// </summary>
    PasswordLogin = 1,
}

/// <summary>
/// SEC-01: kiosk terminal-səviyyəli PIN throttle. Hər machine_key hash-ə görə ardıcıl fail
/// sayğacı — həddə çatanda terminal N dəqiqə lock olur.
///
/// **Niyə terminal-səviyyəli (işçi-səviyyəli deyil):** kiosk terminalında müxtəlif işçilər
/// PIN daxil edir. Bir işçinin öz PIN-ini unutması səbəbindən terminalın onlarla PIN cəhdi
/// olması mümkündür. Terminal-level throttle brute-force-ı məhdudlaşdırır — real işçilərin
/// sürətini yavaşlatmır (onlar öz PIN-ini bilir).
///
/// <remarks>
/// <b>Y-35 qalığı:</b> hədd və müddət artıq <c>KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS</c> /
/// <c>KIOSK_STORE_PIN_LOCKOUT_MINUTES</c>-dən oxunur. Köhnə (kind-siz) imzalar
/// <see cref="PinThrottleKind.KioskTerminalPin"/> kimi davranır; parol yolu
/// <see cref="PinThrottleKind.PasswordLogin"/> ötürməlidir.
/// </remarks>
/// </summary>
public interface IPinThrottle
{
    /// <summary>Cəhddən ƏVVƏL yoxla — kilidli deyilmi.</summary>
    Task<PinThrottleState> CheckAsync(
        Guid tenantId, string machineHash, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="CheckAsync(Guid, string, CancellationToken)"/>
    /// <remarks>Default impl köhnə metoda düşür — test/in-memory adapterlər override etməyə məcbur deyil.</remarks>
    Task<PinThrottleState> CheckAsync(
        Guid tenantId, string machineHash, PinThrottleKind kind,
        CancellationToken cancellationToken = default)
        => CheckAsync(tenantId, machineHash, cancellationToken);

    /// <summary>Cəhd nəticəsini qeyd et. Success ilə cəhddən sonra sayğac sıfırlanmır
    /// (SEC-01 dövrə 3: hücumçu N-1 fail edib öz qanuni girişini gözləməklə sayğacı
    /// pulsuz təmizləyə bilməsin).</summary>
    Task RegisterAttemptAsync(
        Guid tenantId, string machineHash, bool success,
        CancellationToken cancellationToken = default);

    /// <inheritdoc cref="RegisterAttemptAsync(Guid, string, bool, CancellationToken)"/>
    Task RegisterAttemptAsync(
        Guid tenantId, string machineHash, bool success, PinThrottleKind kind,
        CancellationToken cancellationToken = default)
        => RegisterAttemptAsync(tenantId, machineHash, success, cancellationToken);
}

public sealed record PinThrottleState(
    bool IsLocked,
    int FailedAttemptsInWindow,
    DateTimeOffset? LockedUntilUtc);
