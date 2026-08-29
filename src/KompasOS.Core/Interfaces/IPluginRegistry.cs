using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Plugins;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 1 — `plugins` cədvəlinin port təsviri.</summary>
public interface IPluginRegistry
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<Plugin>> ListAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyList<Plugin>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Plugin?> GetAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default);

    Task<Plugin?> GetAsync(TenantScope tenantScope, Guid pluginId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(tenantScope?.TenantId ?? Guid.Empty, pluginId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(Plugin plugin, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, Plugin plugin, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(plugin, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task RemoveAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default);

    Task RemoveAsync(TenantScope tenantScope, Guid pluginId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return RemoveAsync(tenantScope?.TenantId ?? Guid.Empty, pluginId, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// SPEC bölmə 1 — Paket imzasının yoxlanması Infrastructure-dədır.
/// <para>Domendə YALNIZ boolean nəticə + dayces daşıyan sadə DTO gəlir.</para>
/// <para>
/// <b>Wave 9 Batch B qeydi:</b> imza yoxlayıcı tenant scope tələb ETMİR — HMAC açarı
/// vendor-səviyyəli deployment sirridir və hər müştərinin öz açarı olsa belə əlaqə
/// <see cref="IPluginRegistry"/>-nin yazdığı sətrin scope-u ilə təmin olunur, verifier-in
/// özündə yox.
/// </para>
/// </summary>
public interface IPluginSignatureVerifier
{
    Task<PluginSignatureResult> VerifyAsync(
        string packagePath, PluginManifest manifest, string signatureHex, CancellationToken ct = default);
}

public sealed record PluginSignatureResult(bool Verified, string Digest, string? Reason);
