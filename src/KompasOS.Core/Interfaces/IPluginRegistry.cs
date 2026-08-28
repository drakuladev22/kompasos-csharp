using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Plugins;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 1 — `plugins` cədvəlinin port təsviri.</summary>
public interface IPluginRegistry
{
    Task<IReadOnlyList<Plugin>> ListAsync(Guid tenantId, CancellationToken ct = default);
    Task<Plugin?> GetAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default);
    Task SaveAsync(Plugin plugin, CancellationToken ct = default);
    Task RemoveAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default);
}

/// <summary>
/// SPEC bölmə 1 — Paket imzasının yoxlanması Infrastructure-dədır.
/// <para>Domendə YALNIZ boolean nəticə + dayces daşıyan sadə DTO gəlir.</para>
/// </summary>
public interface IPluginSignatureVerifier
{
    Task<PluginSignatureResult> VerifyAsync(
        string packagePath, PluginManifest manifest, string signatureHex, CancellationToken ct = default);
}

public sealed record PluginSignatureResult(bool Verified, string Digest, string? Reason);
