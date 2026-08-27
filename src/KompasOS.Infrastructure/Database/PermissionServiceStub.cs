using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// CSHARP-1 baseline stub. Tam RBAC + 64 flag + hardlock CSHARP-2-də tətbiq olunur.
/// Fail-closed: hər sual FALSE qayıdır (heç kimə heç nə icazə verilmir).
/// </summary>
public sealed class PermissionServiceStub : IPermissionService
{
    private readonly ILogger<PermissionServiceStub> _log;
    public PermissionServiceStub(ILogger<PermissionServiceStub> log) => _log = log;

    public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default)
    {
        _log.LogDebug("PermissionServiceStub.HasPermissionAsync({User}, {Key}) → false", userId, permissionKey);
        return Task.FromResult(false);
    }

    public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
