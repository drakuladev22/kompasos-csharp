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
    Task<IReadOnlyList<Webhook>> ListAsync(Guid tenantId, CancellationToken ct = default);
    Task<Webhook?> GetAsync(Guid tenantId, Guid webhookId, CancellationToken ct = default);
    Task SaveAsync(Webhook webhook, string plainSecret, CancellationToken ct = default);
    Task UpdateActiveAsync(Guid tenantId, Guid webhookId, bool isActive, CancellationToken ct = default);
}
