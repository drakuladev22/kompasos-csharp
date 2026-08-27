using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// CSHARP-3 real impl. <see cref="PinAuthUseCase"/> obyektinin nazik adapteri.
/// (Fayl adı "Stub" olsa da real Argon2id + TOTP + lockout məntiqindən istifadə edir.)
/// </summary>
public sealed class AuthServiceStub : IAuthService
{
    private readonly PinAuthUseCase _pinAuth;
    private readonly ILogger<AuthServiceStub> _log;

    public AuthServiceStub(PinAuthUseCase pinAuth, ILogger<AuthServiceStub> log)
    {
        _pinAuth = pinAuth;
        _log = log;
    }

    public Task<AuthAttemptResult> AuthenticateAsync(Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken = default)
        => _pinAuth.AuthenticateAsync(employeeId, pin, totpCode, cancellationToken);
}
