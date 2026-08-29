using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 2 — 64 `can_*` flag-i, 4-pilləli hardlock, strict iyerarxiya.
/// <remarks>
/// <b>Wave 8 B3 refactor:</b> köhnə imzalar [Obsolete] — bütün metodlar
/// <see cref="TenantScope"/> parametrini məcburi qəbul edir; <c>v_effective_permissions</c>
/// və <c>user_permission_overrides</c> sorğularına tenant filter əlavə edilib
/// (bax TENANT_ISOLATION_ANALYSIS §2.2). Default impl-lər köhnə metoda düşür ki,
/// in-memory adapterlər override etməyə məcbur olmasın.
/// </remarks>
/// </summary>
public interface IPermissionService
{
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scope-lu HasPermission — Root scope halında istifadəçi cross-tenant
    /// icazə görə bilər (vendor tərəfindən audit); adi scope halında yalnız öz tenant-ında.</summary>
    Task<bool> HasPermissionAsync(TenantScope tenantScope, Guid userId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return HasPermissionAsync(userId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    Task<bool> CanGrantAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return CanGrantAsync(actorId, targetId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    Task GrantPermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GrantPermissionAsync(actorId, targetId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    Task RevokePermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return RevokePermissionAsync(actorId, targetId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }
}
