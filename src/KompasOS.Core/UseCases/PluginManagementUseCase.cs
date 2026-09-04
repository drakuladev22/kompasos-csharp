using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Plugins;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Plugins;

/// <summary>
/// SPEC bölmə 1 — Plugin idarəetməsi (Python `plugin_management.py` köçürməsi).
/// <para>
/// <b>Qapılar:</b> Permission.CanManagePlugins (hardlock=ROOT_ONLY) + imza yoxlanması ÖN ŞƏRT +
/// yeni plugin PENDING_APPROVAL doğulur, ayrıca approve tələb edir.
/// </para>
/// </summary>
public sealed class PluginManagementUseCase
{
    private readonly IPluginRegistry _registry;
    private readonly IPluginSignatureVerifier _verifier;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public PluginManagementUseCase(
        IPluginRegistry registry, IPluginSignatureVerifier verifier,
        IPermissionService permissions, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _registry = registry;
        _verifier = verifier;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<PluginListResult> ListAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        if (!await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManagePlugins, ct).ConfigureAwait(false))
            return new PluginListResult(PluginOutcome.NotAuthorized, Array.Empty<Plugin>());
        var plugins = await _registry.ListAsync(scope, ct).ConfigureAwait(false);
        return new PluginListResult(PluginOutcome.Ok, plugins);
    }

    /// <summary>Paketi imza yoxlanmasından KEÇİRİR və PENDING_APPROVAL statusunda yazır.</summary>
    public async Task<PluginResult> InstallAsync(
        Guid tenantId, Guid actorId, string packagePath, PluginManifest manifest, string signatureHex,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManagePlugins, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("plugin.install.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new PluginResult(PluginOutcome.NotAuthorized, null);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PluginResult(PluginOutcome.UntrustedClock, null);

        var verification = await _verifier.VerifyAsync(packagePath, manifest, signatureHex, ct).ConfigureAwait(false);
        if (!verification.Verified)
        {
            // İMZA RƏDD EDİLİRSƏ SƏTİR YARANMIR — etibarsız paketin yolu bazaya düşmür.
            await _audit.WriteAsync("plugin.install.signature_rejected", actorId, auditScope, ct).ConfigureAwait(false);
            return new PluginResult(PluginOutcome.SignatureRejected, null);
        }

        Plugin plugin;
        try
        {
            plugin = Plugin.Register(
                Guid.NewGuid(), tenantId, manifest, verification.Digest,
                packagePath, signatureVerified: true, installedBy: actorId, installedAtUtc: now);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("plugin.install.invalid", actorId, auditScope, ct).ConfigureAwait(false);
            return new PluginResult(PluginOutcome.InvalidInput, null);
        }

        await _registry.SaveAsync(TenantScope.Create(tenantId), plugin, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(plugin.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("plugin.installed", actorId, auditScope, ct).ConfigureAwait(false);
        return new PluginResult(PluginOutcome.Ok, plugin);
    }

    public async Task<PluginResult> ApproveAsync(
        Guid tenantId, Guid actorId, Guid pluginId, CancellationToken ct = default)
        => await ChangeStatusAsync(tenantId, actorId, pluginId, approve: true, ct).ConfigureAwait(false);

    public async Task<PluginResult> DisableAsync(
        Guid tenantId, Guid actorId, Guid pluginId, CancellationToken ct = default)
        => await ChangeStatusAsync(tenantId, actorId, pluginId, approve: false, ct).ConfigureAwait(false);

    public async Task<PluginResult> RemoveAsync(
        Guid tenantId, Guid actorId, Guid pluginId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        if (!await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManagePlugins, ct).ConfigureAwait(false))
            return new PluginResult(PluginOutcome.NotAuthorized, null);

        var plugin = await _registry.GetAsync(scope, pluginId, ct).ConfigureAwait(false);
        if (plugin is null)
            return new PluginResult(PluginOutcome.NotFound, null);

        // Soft-delete YOX (Python izahı): plugin = kod parçası, tarixi sətirlərə istinad etmir.
        await _registry.RemoveAsync(scope, pluginId, ct).ConfigureAwait(false);
        await _audit.WriteAsync("plugin.removed", actorId, scope, ct).ConfigureAwait(false);
        return new PluginResult(PluginOutcome.Ok, plugin);
    }

    private async Task<PluginResult> ChangeStatusAsync(
        Guid tenantId, Guid actorId, Guid pluginId, bool approve, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        if (!await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManagePlugins, ct).ConfigureAwait(false))
            return new PluginResult(PluginOutcome.NotAuthorized, null);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PluginResult(PluginOutcome.UntrustedClock, null);

        var plugin = await _registry.GetAsync(scope, pluginId, ct).ConfigureAwait(false);
        if (plugin is null)
            return new PluginResult(PluginOutcome.NotFound, null);

        if (approve) plugin.Approve(actorId, now); else plugin.Disable(actorId, now);

        await _registry.SaveAsync(scope, plugin, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(plugin.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(approve ? "plugin.approved" : "plugin.disabled", actorId, scope, ct).ConfigureAwait(false);
        return new PluginResult(PluginOutcome.Ok, plugin);
    }
}

public enum PluginOutcome
{
    Ok = 0,
    NotAuthorized = 1,
    UntrustedClock = 2,
    SignatureRejected = 3,
    InvalidInput = 4,
    NotFound = 5,
}

public sealed record PluginResult(PluginOutcome Outcome, Plugin? Plugin);
public sealed record PluginListResult(PluginOutcome Outcome, IReadOnlyList<Plugin> Plugins);
