using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Branding;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC TENANT-1 Faza 2 — `tenant_branding` cədvəli portu.</summary>
public interface ITenantBrandingRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<TenantBranding?> GetAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(TenantBranding branding, CancellationToken ct = default);
}
