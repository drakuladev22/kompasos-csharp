using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Webhooks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 12.2 — `webhook_endpoints` cədvəli portu.
/// <para>Plain-text `secret` <see cref="SaveAsync"/>-ə ayrıca parametr — implementasiya
/// şifrələyib `secret_encrypted`-ə yazır; domain YALNIZ handle daşıyır.</para>
/// </summary>
public interface IWebhookRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<Webhook>> ListAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<Webhook?> GetAsync(Guid tenantId, Guid webhookId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(Webhook webhook, string plainSecret, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task UpdateActiveAsync(Guid tenantId, Guid webhookId, bool isActive, CancellationToken ct = default);
}
