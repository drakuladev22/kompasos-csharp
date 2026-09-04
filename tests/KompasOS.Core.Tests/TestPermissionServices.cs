using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.Tests;

/// <summary>
/// Testlər üçün <see cref="IPermissionService"/> saxtaları.
/// <para>
/// Ayrı fayla çıxarılıb, çünki icazə qapısı bir neçə use case-ə əlavə edildikdən sonra
/// eyni saxta 5+ test faylında təkrarlanırdı.
/// </para>
/// </summary>
public static class TestPermissions
{
    /// <summary>Hər icazəni verir — icazə qapısını YOX, başqa invariantı yoxlayan testlər üçün.</summary>
    public static IPermissionService AllowAll() => new AllowAllPermissionService();

    /// <summary>Heç bir icazə vermir — qapının fail-closed olduğunu yoxlamaq üçün.</summary>
    public static IPermissionService DenyAll() => new SetBasedPermissionService(new HashSet<string>());

    /// <summary>Yalnız göstərilən flag-ləri verir.</summary>
    public static IPermissionService Only(params Permission[] permissions)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in permissions) keys.Add(PermissionCatalog.DbKey(p));
        return new SetBasedPermissionService(keys);
    }

    private sealed class AllowAllPermissionService : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class SetBasedPermissionService : IPermissionService
    {
        private readonly HashSet<string> _granted;
        public SetBasedPermissionService(HashSet<string> granted) => _granted = granted;

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(_granted.Contains(permissionKey));
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
