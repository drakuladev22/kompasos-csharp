using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// CSHARP-1 baseline stub. Faktiki PIN/2FA məntiqi CSHARP-3 FAZA 1-də tətbiq olunur.
/// DI-in bağlana biləcəyi tam qanuni bir sinif ki, tətbiq boot etsin.
/// </summary>
public sealed class AuthServiceStub : IAuthService
{
    private readonly ILogger<AuthServiceStub> _log;
    public AuthServiceStub(ILogger<AuthServiceStub> log) => _log = log;

    public Task<AuthAttemptResult> AuthenticateAsync(string pin, string? totpCode, CancellationToken cancellationToken = default)
    {
        _log.LogWarning("AuthService hələ tətbiq olunmayıb — CSHARP-3-də əlavə edilir.");
        return Task.FromResult(new AuthAttemptResult(AuthOutcome.InvalidCredentials, null, null));
    }
}
