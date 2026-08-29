using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Webhooks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 12.2 — `webhook_endpoints` cədvəli portu.
/// <para>Plain-text `secret` <see cref="SaveAsync"/>-ə ayrıca parametr — implementasiya
/// şifrələyib `secret_encrypted`-ə yazır; domain YALNIZ handle daşıyır.</para>
/// </summary>
public interface IWebhookRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<Webhook>> ListAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyList<Webhook>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Webhook?> GetAsync(Guid tenantId, Guid webhookId, CancellationToken ct = default);

    Task<Webhook?> GetAsync(TenantScope tenantScope, Guid webhookId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(tenantScope?.TenantId ?? Guid.Empty, webhookId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(Webhook webhook, string plainSecret, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, Webhook webhook, string plainSecret, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(webhook, plainSecret, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task UpdateActiveAsync(Guid tenantId, Guid webhookId, bool isActive, CancellationToken ct = default);

    Task UpdateActiveAsync(TenantScope tenantScope, Guid webhookId, bool isActive, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return UpdateActiveAsync(tenantScope?.TenantId ?? Guid.Empty, webhookId, isActive, ct);
#pragma warning restore CS0618
    }
}
