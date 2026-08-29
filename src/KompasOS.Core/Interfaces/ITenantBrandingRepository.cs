using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Branding;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC TENANT-1 Faza 2 — `tenant_branding` cədvəli portu.</summary>
public interface ITenantBrandingRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<TenantBranding?> GetAsync(Guid tenantId, CancellationToken ct = default);

    Task<TenantBranding?> GetAsync(TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(tenantId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(TenantBranding branding, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, TenantBranding branding, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(branding, ct);
#pragma warning restore CS0618
    }
}
