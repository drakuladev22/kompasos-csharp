using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Plugins;

/// <summary>SPEC bölmə 1 — `plugins.status` DB CHECK-inin güzgüsü.</summary>
public enum PluginStatus
{
    /// <summary>Quraşdırıldı, hələ Root/CEO təsdiqi gözləyir. TERMINAL DEYİL.</summary>
    PendingApproval = 0,
    /// <summary>Aktivdir — sandbox alt-prosesində icra oluna bilir.</summary>
    Approved = 1,
    /// <summary>Söndürülüb — kod diskdə qalır, icra olunmur.</summary>
    Disabled = 2,
}

/// <summary>Manifest snapshot — Domain oxuduğu minimal sahə.</summary>
public sealed record PluginManifest(
    string Name,
    string Version,
    string Publisher,
    IReadOnlyList<string> Capabilities);

/// <summary>
/// SPEC bölmə 1 — Quraşdırılmış plugin aqreqatı.
/// <para>
/// <b>İmzasız plugin quraşdırılmır (modul başlığı):</b> sandbox NƏ EDƏ BİLƏCƏYİNİ məhdudlaşdırır,
/// KİM YAZDIĞINI DEYİL. Ona görə <see cref="Register"/> `signatureVerified: false` qəbul etmir.
/// </para>
/// <para>
/// <b>Yeni plugin DƏRHAL AKTİV OLMUR:</b> `PENDING_APPROVAL` doğulur; ayrıca <see cref="Approve"/>
/// tələb olunur — «səhvən quraşdırdım» ilə «işlətməyə razıyam» arasında qərar bir klikdə yayınmasın.
/// </para>
/// </summary>
public sealed class Plugin : AggregateRoot
{
    private Plugin(
        Guid pluginId, Guid tenantId, PluginManifest manifest, string digest,
        PluginStatus status, string packagePath, Guid installedBy,
        DateTimeOffset installedAtUtc, Guid? lastChangedBy, DateTimeOffset? lastChangedAtUtc)
    {
        Id = pluginId;
        TenantId = tenantId;
        Manifest = manifest;
        Digest = digest;
        Status = status;
        PackagePath = packagePath;
        InstalledBy = installedBy;
        InstalledAtUtc = installedAtUtc;
        LastChangedBy = lastChangedBy;
        LastChangedAtUtc = lastChangedAtUtc;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public PluginManifest Manifest { get; }
    /// <summary>İmza yoxlamasından qayıdan paket dayces (sadəcə plugin bir dəfə imzalanmışsa mövcud).</summary>
    public string Digest { get; }
    public PluginStatus Status { get; private set; }
    public string PackagePath { get; }
    public Guid InstalledBy { get; }
    public DateTimeOffset InstalledAtUtc { get; }
    public Guid? LastChangedBy { get; private set; }
    public DateTimeOffset? LastChangedAtUtc { get; private set; }

    public bool IsEnabled => Status == PluginStatus.Approved;

    /// <summary>
    /// Repository yenidən qurma üçün. Faktı «imzasız plugin heç vaxt yazılmır» invariantı
    /// yeni yaradılma yolunda tutulur — hydrate isə DB-də mövcud sətri sadəcə oxuyur.
    /// </summary>
    public static Plugin Hydrate(
        Guid pluginId, Guid tenantId, PluginManifest manifest, string digest,
        PluginStatus status, string packagePath, Guid installedBy,
        DateTimeOffset installedAtUtc, Guid? lastChangedBy, DateTimeOffset? lastChangedAtUtc)
        => new(pluginId, tenantId, manifest, digest, status, packagePath, installedBy,
               installedAtUtc, lastChangedBy, lastChangedAtUtc);

    /// <summary>Yeni sətir yaradır — imza doğrulanmış olmalıdır (yoxsa metod istisna atır).</summary>
    public static Plugin Register(
        Guid pluginId, Guid tenantId, PluginManifest manifest, string digest,
        string packagePath, bool signatureVerified, Guid installedBy, DateTimeOffset installedAtUtc)
    {
        RequireUtc(installedAtUtc, nameof(installedAtUtc));
        if (!signatureVerified)
            throw new InvalidOperationException(
                "İmzası doğrulanmamış plugin quraşdırıla bilməz — sandbox mənbə tanımır.");
        if (string.IsNullOrWhiteSpace(digest))
            throw new InvalidOperationException("Plugin dayces boş ola bilməz.");
        if (string.IsNullOrWhiteSpace(packagePath))
            throw new InvalidOperationException("Plugin package_path boş ola bilməz.");

        var plugin = new Plugin(pluginId, tenantId, manifest, digest,
            PluginStatus.PendingApproval, packagePath, installedBy, installedAtUtc, null, null);
        plugin.RecordEvent(new PluginInstalledEvent(pluginId, tenantId, manifest.Name, digest, installedBy, installedAtUtc));
        return plugin;
    }

    public void Approve(Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (Status == PluginStatus.Approved) return;   // idempotent
        Status = PluginStatus.Approved;
        LastChangedBy = actorId;
        LastChangedAtUtc = atUtc;
        RecordEvent(new PluginStatusChangedEvent(Id, TenantId, PluginStatus.Approved, actorId, atUtc));
    }

    public void Disable(Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (Status == PluginStatus.Disabled) return;
        Status = PluginStatus.Disabled;
        LastChangedBy = actorId;
        LastChangedAtUtc = atUtc;
        RecordEvent(new PluginStatusChangedEvent(Id, TenantId, PluginStatus.Disabled, actorId, atUtc));
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException($"«{field}» UTC olmalıdır.", field);
    }
}

public sealed record PluginInstalledEvent(
    Guid PluginId, Guid TenantId, string Name, string Digest, Guid InstalledBy, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record PluginStatusChangedEvent(
    Guid PluginId, Guid TenantId, PluginStatus NewStatus, Guid ActorId, DateTimeOffset OccurredAt) : IDomainEvent;
