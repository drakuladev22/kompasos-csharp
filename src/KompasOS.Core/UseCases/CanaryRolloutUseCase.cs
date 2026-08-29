using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC V2 — Canary rollout + rollback.
/// Yeni versiya YALNIZ seçilmiş tenant-lara göndərilir; problem çıxarsa əvvəlki versiyaya geri qayıdış.
/// </summary>
public sealed class CanaryRolloutUseCase
{
    private readonly IAppVersionStore _versions;
    private readonly IAuditLog _audit;

    public CanaryRolloutUseCase(IAppVersionStore versions, IAuditLog audit)
    {
        _versions = versions;
        _audit = audit;
    }

    public async Task<Guid> PublishAsync(string versionTag, IReadOnlyCollection<Guid> targetTenants, Guid actorId, CancellationToken ct = default)
    {
        if (targetTenants.Count == 0)
            throw new InvalidOperationException("Ən azı bir tenant seçilməlidir (canary üçün).");
        var id = await _versions.CreateAsync(versionTag, targetTenants, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"canary.published:{versionTag}:{targetTenants.Count}_tenants", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return id;
    }

    public async Task<bool> RollbackAsync(Guid versionId, string reason, Guid actorId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10)
        {
            // Rədd edilən cəhd də audit-ə düşür — sükutlu rədd forensika-nı sındırırdı.
            await _audit.WriteAsync($"canary.rollback_rejected:{versionId}:short_reason", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            return false;
        }
        var ok = await _versions.RollbackAsync(versionId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? $"canary.rolled_back:{versionId}:{reason}" : "canary.rollback_failed", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public interface IAppVersionStore
{
    Task<Guid> CreateAsync(string versionTag, IReadOnlyCollection<Guid> targetTenants, CancellationToken cancellationToken = default);
    Task<bool> RollbackAsync(Guid versionId, CancellationToken cancellationToken = default);
}
