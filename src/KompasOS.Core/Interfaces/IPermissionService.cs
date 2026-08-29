using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 2 — 64 `can_*` flag-i, 4-pilləli hardlock, strict iyerarxiya.
/// Tam üzvləri CSHARP-2-də doldurulur. Marker interfeys FAZA 4 DI üçün.
/// <remarks>
/// <b>Batch B refactor:</b> user_id-nin qlobal unikallığına güvənən oxumalar
/// <see cref="KompasOS.Core.Domain.Auth.TenantScope"/> parametrini məcburi qəbul edəcək —
/// <c>v_effective_permissions</c> və <c>user_permission_overrides</c> sorğularına
/// tenant filter əlavə olunacaq (bax TENANT_ISOLATION_ANALYSIS §2.2).
/// </remarks>
/// </summary>
public interface IPermissionService
{
    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default);

    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);
}
