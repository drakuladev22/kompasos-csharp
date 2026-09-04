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

    /// <remarks>
    /// Y-04: <see cref="IAuthService"/> imzasında tenant scope-u yoxdur, ona görə burada
    /// <see cref="PinAuthUseCase"/>-in köhnə overload-u çağırılır — o, scope-u
    /// <c>IAmbientTenantContext</c>-dən bərpa edir və kontekst yoxdursa FAIL-CLOSED atır.
    /// Sükutla <c>TenantScope.Root</c>-a düşən köhnə davranış BURADAN da qaldırılıb.
    /// </remarks>
    public Task<AuthAttemptResult> AuthenticateAsync(Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken = default)
#pragma warning disable CS0618 // IAuthService hələ scope-suz imza daşıyır
        => _pinAuth.AuthenticateAsync(employeeId, pin, totpCode, cancellationToken);
#pragma warning restore CS0618
}
