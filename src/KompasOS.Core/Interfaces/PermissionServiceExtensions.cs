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
    public static Task<bool> HasPermissionAsync(this IPermissionService svc, Guid userId, Permission permission, CancellationToken ct = default)
        => svc.HasPermissionAsync(userId, PermissionCatalog.DbKey(permission), ct);

    public static Task<bool> CanGrantAsync(this IPermissionService svc, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
        => svc.CanGrantAsync(actorId, targetId, PermissionCatalog.DbKey(permission), ct);

    public static Task GrantPermissionAsync(this IPermissionService svc, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
        => svc.GrantPermissionAsync(actorId, targetId, PermissionCatalog.DbKey(permission), ct);

    public static Task RevokePermissionAsync(this IPermissionService svc, Guid actorId, Guid targetId, Permission permission, CancellationToken ct = default)
        => svc.RevokePermissionAsync(actorId, targetId, PermissionCatalog.DbKey(permission), ct);
}
