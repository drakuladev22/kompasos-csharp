using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `PinHandshakeUseCase.authenticate` C# portu (authentication.py:425).
/// Kiosk terminalında **anonim PIN** — hansı işçinin PIN-i olduğunu authenticator tapır:
/// verilmiş store-un aktiv işçilərinin `pin_hash`-lərini bir-bir Argon2 verify edir.
///
/// **SEC**:
/// - Terminal-səviyyəli throttle (IPinThrottle) — cəhddən əvvəl və sonra çağırılır
/// - Machine hash (IMachineIdentity) — throttle açarına daxildir
/// - Uğur halında da throttle sayğacı sıfırlanmır (SEC-01 dövrə 3)
/// - Fail-closed: throttle və ya store lookup xətası → InternalError, kiosk açılmır
/// </summary>
public interface IKioskPinAuthenticator
{
    /// <summary>Kiosk PIN cəhdi. Uğur halında active employee metadata qaytarır.</summary>
    Task<KioskAuthResult> AuthenticateAsync(
        Guid tenantId,
        Guid? storeId,
        string pin,
        CancellationToken cancellationToken = default);
}

public enum KioskAuthOutcome
{
    Success = 0,
    InvalidPin = 1,
    /// <summary>Terminal lock (5 fail / 2 dq → 15 dq lockout).</summary>
    TerminalLocked = 2,
    /// <summary>Employee lockout (pin_locked_until > now).</summary>
    AccountLocked = 3,
    /// <summary>
    /// Eyni PIN birdən çox aktiv işçiyə uyğun gəldi — kimliyi müəyyən etmək mümkün deyil.
    /// 4 rəqəmli PIN = 10 000 variant; 30 işçili mağazada kollisiya ehtimalı ~%35-dir.
    /// Fail-closed: birini seçmək əvəzinə giriş rədd olunur (əks halda A-nın girişi
    /// B-nin adına yazıla və cərimə səhv işçiyə düşə bilər).
    /// </summary>
    AmbiguousPin = 4,
    /// <summary>Config və ya DB əlçatan deyil.</summary>
    InternalError = 99,
}

public sealed record KioskAuthResult(
    KioskAuthOutcome Outcome,
    Guid? EmployeeId = null,
    Guid? TenantId = null,
    Guid? StoreId = null,
    SystemRole Role = SystemRole.Seller,
    string? FullName = null,
    string? PositionName = null,
    string? DiagnosticMessage = null,
    TimeSpan? LockoutRemaining = null);
