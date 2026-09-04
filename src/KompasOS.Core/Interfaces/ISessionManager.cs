using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `SessionManagementUseCase` (authentication.py) C# portu — SEC-011.
///
/// **Model:** raw token yalnız istifadəçiyə/klientə qaytarılır; store-da yalnız SHA-256
/// hash saxlanır (token DB oğurluğu halında da istifadəçi sessiyasına giriş olmasın).
/// Absolute və idle timeout AYRICA — hər Touch idle-i sıfırlayır amma absolute-i toxumur.
/// </summary>
public interface ISessionManager
{
    /// <summary>Yeni sessiya yaradır; raw token və handle qaytarır.</summary>
    Task<IssuedSession> IssueAsync(
        Guid tenantId,
        Guid employeeId,
        SessionProfile profile,
        string? ipAddress = null,
        string? deviceUuid = null,
        CancellationToken cancellationToken = default);

    /// <summary>Token yoxlayır; expired/revoked halda null.</summary>
    Task<SessionSnapshot?> ValidateAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>Idle timeout-u sıfırlayır (activity ping). Session tapılmasa səssiz keçir.</summary>
    Task TouchAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>Sessiyanı bağlayır (logout, admin revoke). Idempotent.</summary>
    Task RevokeAsync(string token, string? reason = null, CancellationToken cancellationToken = default);
}

/// <summary>Yeni yaradılan sessiya — <see cref="Token"/> yalnız burada qaytarılır (store-da hash var).</summary>
public sealed record IssuedSession(
    string Token,
    Guid SessionId,
    Guid EmployeeId,
    Guid TenantId,
    SessionProfile Profile,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset AbsoluteExpiryUtc,
    TimeSpan IdleTimeout);

/// <summary>Validasiya nəticəsi — active sessiyanın metadata-sı.</summary>
public sealed record SessionSnapshot(
    Guid SessionId,
    Guid EmployeeId,
    Guid TenantId,
    SessionProfile Profile,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset LastActivityUtc,
    DateTimeOffset AbsoluteExpiryUtc);
