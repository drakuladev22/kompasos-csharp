using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <c>auth_sessions</c> cədvəli üçün port (SPEC SEC-011).
/// Python <c>domain/interfaces/ports.AuthSessionRepository</c>-nin ekvivalenti.
/// </summary>
public interface IAuthSessionStore
{
    /// <summary>Token hash-ə görə sessiya tapır (tenant scope daxilində). Tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AuthSession?> GetByTokenHashAsync(Guid tenantId, string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>Sessiyanı id-yə görə tapır. Tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AuthSession?> GetByIdAsync(Guid tenantId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Sessiyanı upsert edir (issue, touch, revoke — hamısı bu yolla).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(AuthSession session, CancellationToken cancellationToken = default);
}
