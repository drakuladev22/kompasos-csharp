using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Tip-təhlükəsiz köməkçilər: <see cref="Permission"/> enum-u ilə çağırış üçün.
/// DB tərəfi hələ də string key ilə işləyir, amma C# kodu enum-la güvənli qalır.
/// </summary>
public static class PermissionServiceExtensions
{
    public static Task<bool> HasPermissionAsync(this IPermissionService svc, TenantScope tenantScope, Guid userId, Permission permission, CancellationToken ct = default)
        => svc.HasPermissionAsync(tenantScope, userId, PermissionCatalog.DbKey(permission), ct);

    public static Task<bool> CanGrantAsync(this IPermissionService svc, TenantScope tenantScope, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
        => svc.CanGrantAsync(tenantScope, actorId, targetId, PermissionCatalog.DbKey(permission), ct);

    public static Task GrantPermissionAsync(this IPermissionService svc, TenantScope tenantScope, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
        => svc.GrantPermissionAsync(tenantScope, actorId, targetId, PermissionCatalog.DbKey(permission), ct);

    public static Task RevokePermissionAsync(this IPermissionService svc, TenantScope tenantScope, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
        => svc.RevokePermissionAsync(tenantScope, actorId, targetId, PermissionCatalog.DbKey(permission), ct);

    // Wave 12: köhnə Guid-only extension-lar hələ mövcuddur (Obsolete işarəsiz — obyektiv
    // olaraq daxildə tenant scope ötürməyən köhnə IPermissionService overload-una düşür,
    // deprecation siqnalı interface səviyyəsində verilib). Callsite miqrasiyası tamamlandıqda
    // silinə bilər.
    public static Task<bool> HasPermissionAsync(this IPermissionService svc, Guid userId, Permission permission, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return svc.HasPermissionAsync(userId, PermissionCatalog.DbKey(permission), ct);
#pragma warning restore CS0618
    }

    public static Task<bool> CanGrantAsync(this IPermissionService svc, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return svc.CanGrantAsync(actorId, targetId, PermissionCatalog.DbKey(permission), ct);
#pragma warning restore CS0618
    }

    public static Task GrantPermissionAsync(this IPermissionService svc, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return svc.GrantPermissionAsync(actorId, targetId, PermissionCatalog.DbKey(permission), ct);
#pragma warning restore CS0618
    }

    public static Task RevokePermissionAsync(this IPermissionService svc, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return svc.RevokePermissionAsync(actorId, targetId, PermissionCatalog.DbKey(permission), ct);
#pragma warning restore CS0618
    }
}
