using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — PIN + (istəyə bağlı) 2FA giriş axını. Lockout məntiqi burada mərkəzləşdirilib.
/// Real infrastruktur (DB, TOTP) DI ilə injektə edilir.
/// </summary>
public sealed class PinAuthUseCase
{
    private readonly IEmployeeCredentialsStore _store;
    private readonly IPinHasher _hasher;
    private readonly ITotpVerifier _totp;
    private readonly PinPolicy _policy;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;

    public PinAuthUseCase(
        IEmployeeCredentialsStore store,
        IPinHasher hasher,
        ITotpVerifier totp,
        IAuditLog audit,
        IServerClock clock,
        PinPolicy? policy = null)
    {
        _store = store;
        _hasher = hasher;
        _totp = totp;
        _audit = audit;
        _clock = clock;
        _policy = policy ?? PinPolicy.Default;
    }

    public async Task<AuthAttemptResult> AuthenticateAsync(Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken = default)
    {
        var creds = await _store.GetAsync(TenantScope.Root, employeeId, cancellationToken).ConfigureAwait(false);
        if (creds is null || creds.IsDeactivated)
        {
            await _audit.WriteAsync("auth.pin.no_user", employeeId, TenantScope.Root, cancellationToken).ConfigureAwait(false);
            return new AuthAttemptResult(AuthOutcome.Deactivated, null, null);
        }

        // Lockout yoxlaması — server vaxtı ilə (IServerClock deterministik test üçün).
        var (now, _) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        if (creds.LockedUntilUtc is DateTimeOffset until && until > now)
        {
            var remaining = until - now;
            await _audit.WriteAsync("auth.pin.locked", employeeId, TenantScope.Root, cancellationToken).ConfigureAwait(false);
            return new AuthAttemptResult(AuthOutcome.LockedOut, null, remaining);
        }

        if (string.IsNullOrEmpty(creds.PinHash) || !_hasher.Verify(pin, creds.PinHash))
        {
            var newFailed = creds.FailedAttempts + 1;
            DateTimeOffset? newLocked = null;
            if (newFailed >= _policy.MaxFailedAttempts)
            {
                newLocked = now.AddMinutes(_policy.LockoutMinutes);
            }
            await _store.UpdateAttemptsAsync(TenantScope.Root, employeeId, newFailed, newLocked, cancellationToken).ConfigureAwait(false);
            await _audit.WriteAsync("auth.pin.invalid", employeeId, TenantScope.Root, cancellationToken).ConfigureAwait(false);
            return new AuthAttemptResult(AuthOutcome.InvalidCredentials, null, newLocked - now);
        }

        // 2FA (əgər aktivdirsə)
        if (creds.TotpSecret is not null)
        {
            if (string.IsNullOrEmpty(totpCode))
            {
                return new AuthAttemptResult(AuthOutcome.TotpRequired, null, null);
            }
            if (!_totp.Verify(creds.TotpSecret, totpCode))
            {
                await _audit.WriteAsync("auth.totp.invalid", employeeId, TenantScope.Root, cancellationToken).ConfigureAwait(false);
                return new AuthAttemptResult(AuthOutcome.TotpInvalid, null, null);
            }
        }

        // Uğur — sayğac sıfırlanır.
        await _store.UpdateAttemptsAsync(TenantScope.Root, employeeId, 0, null, cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync("auth.success", employeeId, TenantScope.Root, cancellationToken).ConfigureAwait(false);
        return new AuthAttemptResult(AuthOutcome.Success, employeeId, null);
    }
}

public sealed record EmployeeCredentials(
    Guid EmployeeId,
    string? PinHash,
    string? TotpSecret,
    int FailedAttempts,
    DateTimeOffset? LockedUntilUtc,
    bool IsDeactivated);

public interface IEmployeeCredentialsStore
{
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə imza [Obsolete] — PIN hash/lockout oxu-yazısı per-tenant
    /// izolyasiya edilməlidir, çünki eyni <c>employee_id</c> müxtəlif tenant-lərdə görünə
    /// bilər (kadr köçürməsi, test data). TenantScope overload-una köçürül.
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu oxu: <c>SELECT ... WHERE id = @id AND (Root OR tenant_id = @tenantId)</c>.
    /// Default impl köhnə metoda düşür — in-memory adapterlər override etməyə məcbur deyil.
    /// </summary>
    Task<EmployeeCredentials?> GetAsync(KompasOS.Core.Domain.Auth.TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetAsync(employeeId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <remarks>Wave 8 B3: TenantScope overload-una keç.</remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task UpdateAttemptsAsync(Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scope-lu yazı: UPDATE WHERE-də tenant filter var — cross-tenant
    /// employee_id kollisyası halında yalnış sətri toxumur.</summary>
    Task UpdateAttemptsAsync(KompasOS.Core.Domain.Auth.TenantScope tenantScope, Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return UpdateAttemptsAsync(employeeId, failedAttempts, lockedUntilUtc, cancellationToken);
#pragma warning restore CS0618
    }
}

public interface ITotpVerifier
{
    bool Verify(string secret, string code);
}

public interface IAuditLog
{
    /// <summary>
    /// <b>Wave 7 tenant isolation:</b> köhnə imza — cərgəyə <c>tenant_id</c> NULL yazır (vendor/cross-tenant
    /// oxu üçün Root sentinel-i ilə eyni). Yeni çağırılar aşağıdakı <see cref="WriteAsync(string, Guid?, TenantScope, CancellationToken)"/>
    /// overload-una köçürülməlidir — audit-critical row-larda tenant izolyasiyası birinci qatdır
    /// (bax <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §1.1).
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §1.1)")]
    Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu audit yazısı. INSERT sətrində <c>tenant_id</c> sütunu doldurulur.
    /// <para>
    /// <b>Root scope davranışı:</b> <see cref="TenantScope.Root"/> keçirsə <c>tenant_id</c> = <c>NULL</c>
    /// yazılır (vendor/master audit izi cross-tenant görünür — bu, "kimsə context set etməyi
    /// unutdu" ilə fərqli semantikadır, çünki Root scope bilərəkdən seçilmiş sentineldir).
    /// </para>
    /// <para>
    /// <b>Default impl:</b> köhnə <see cref="WriteAsync(string, Guid?, CancellationToken)"/>-ə düşür —
    /// test/in-memory adapterləri override etməyə məcbur DEYİL. Real Postgres adapter-i
    /// (<c>SupabaseAuditLog</c>) override edir ki, <c>tenant_id</c> sütunu doldurulsun.
    /// </para>
    /// </summary>
    Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return WriteAsync(action, subjectId, cancellationToken);
#pragma warning restore CS0618
    }
}
