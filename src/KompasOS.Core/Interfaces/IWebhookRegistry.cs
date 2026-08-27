using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC V2 — API/Webhook genişlənmə səthi. ROOT panelindən idarə edilir.
/// Hər çağırış audit_log-a düşür və sürət-limit (per-minute) tətbiq olunur.
/// </summary>
public interface IWebhookRegistry
{
    Task<IReadOnlyList<WebhookEndpoint>> ListAsync(string eventType, CancellationToken cancellationToken = default);
    Task DispatchAsync(string eventType, object payload, CancellationToken cancellationToken = default);
}

public sealed record WebhookEndpoint(
    System.Guid Id,
    string EventType,
    string Url,
    bool IsActive,
    int MaxPerMinute);
