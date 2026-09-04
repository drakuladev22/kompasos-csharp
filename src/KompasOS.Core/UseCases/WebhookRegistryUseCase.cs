using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Webhooks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Webhooks;

/// <summary>
/// SPEC v2 Faza 12.2 (Python `webhook_registry.py` köçürməsi) — Webhook reyestri.
/// <para>
/// Yalnız Permission.CanManageWebhooks (hardlock=ROOT_ONLY) daşıyıcı Root idarə edə bilir.
/// URL yoxlaması (HTTPS + SSRF blok) və hadisə adı normallaşması domendədir.
/// </para>
/// </summary>
public sealed class WebhookRegistryUseCase
{
    private readonly IWebhookRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public WebhookRegistryUseCase(
        IWebhookRepository repo, IPermissionService permissions, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<WebhookListResult> ListAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageWebhooks, ct).ConfigureAwait(false))
            return new WebhookListResult(WebhookOutcome.NotAuthorized, Array.Empty<Webhook>());
        var items = await _repo.ListAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
        return new WebhookListResult(WebhookOutcome.Ok, items);
    }

    public async Task<WebhookResult> RegisterAsync(
        Guid tenantId, Guid actorId, string eventType, string targetUrl, string secret,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageWebhooks, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("webhook.register.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new WebhookResult(WebhookOutcome.NotAuthorized, null);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new WebhookResult(WebhookOutcome.UntrustedClock, null);

        Webhook webhook;
        try
        {
            webhook = Webhook.Register(Guid.NewGuid(), tenantId, eventType, targetUrl, secret, actorId, now);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("webhook.register.invalid", actorId, auditScope, ct).ConfigureAwait(false);
            return new WebhookResult(WebhookOutcome.InvalidInput, null);
        }

        // Plain açar YALNIZ TƏK dəfə repository-ə ötürülür — dərhal şifrələnib atılır.
        await _repo.SaveAsync(TenantScope.Create(tenantId), webhook, secret, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(webhook.CollectEvents(), ct).ConfigureAwait(false);
        // AUDIT ACARI DAŞIMIR — audit ekranda oxunur.
        await _audit.WriteAsync("webhook.registered", actorId, auditScope, ct).ConfigureAwait(false);
        return new WebhookResult(WebhookOutcome.Ok, webhook);
    }

    public async Task<WebhookResult> SetActiveAsync(
        Guid tenantId, Guid actorId, Guid webhookId, bool isActive, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageWebhooks, ct).ConfigureAwait(false))
            return new WebhookResult(WebhookOutcome.NotAuthorized, null);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new WebhookResult(WebhookOutcome.UntrustedClock, null);

        var webhook = await _repo.GetAsync(TenantScope.Create(tenantId), webhookId, ct).ConfigureAwait(false);
        if (webhook is null)
            return new WebhookResult(WebhookOutcome.NotFound, null);

        if (isActive) webhook.Activate(actorId, now); else webhook.Deactivate(actorId, now);
        await _repo.UpdateActiveAsync(TenantScope.Create(tenantId), webhookId, isActive, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(webhook.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(isActive ? "webhook.activated" : "webhook.deactivated", actorId, auditScope, ct).ConfigureAwait(false);
        return new WebhookResult(WebhookOutcome.Ok, webhook);
    }
}

public enum WebhookOutcome
{
    Ok = 0,
    NotAuthorized = 1,
    UntrustedClock = 2,
    InvalidInput = 3,
    NotFound = 4,
}

public sealed record WebhookResult(WebhookOutcome Outcome, Webhook? Webhook);
public sealed record WebhookListResult(WebhookOutcome Outcome, IReadOnlyList<Webhook> Webhooks);
