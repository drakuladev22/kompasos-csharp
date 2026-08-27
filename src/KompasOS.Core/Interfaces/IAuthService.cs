using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Autentifikasiya (PIN, 2FA, sessiya). Tam üzvləri CSHARP-3-də tətbiq olunur.
/// Bu marker interfeys FAZA 4-də DI-container-ə bağlanmaq üçündür.
/// </summary>
public interface IAuthService
{
    /// <summary>PIN + (istəyə bağlı) TOTP kodu ilə giriş cəhdi. Kiosk-mühiti üçün overload.</summary>
    Task<AuthAttemptResult> AuthenticateAsync(Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken = default);
}

public enum AuthOutcome
{
    Success = 0,
    InvalidCredentials = 1,
    LockedOut = 2,
    TotpRequired = 3,
    TotpInvalid = 4,
    Deactivated = 5
}

public sealed record AuthAttemptResult(AuthOutcome Outcome, Guid? UserId, TimeSpan? LockoutRemaining);
