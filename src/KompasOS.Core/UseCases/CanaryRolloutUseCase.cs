using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC V2 — Canary rollout + rollback.
/// Yeni versiya YALNIZ seçilmiş tenant-lara göndərilir; problem çıxarsa əvvəlki versiyaya geri qayıdış.
/// </summary>
/// <summary>
/// <b>VENDOR İNFRASTRUKTURU GÖZLƏYİR (#26) — istehsalatda ekranı YOXDUR.</b>
///
/// <para>
/// Canary rollout VENDOR tərəfin əməliyyatıdır: versiyanı bir neçə müştəriyə açıb nəticəni
/// izləmək. Müştəri tərəfdə isə məcburi yeniləmə əmri artıq İŞLƏYİR — Master paneldəki
/// «Yeniləmə yayımı» ekranı <c>ITenantUpdatePublisher</c> ilə manifesti müştərinin öz
/// bazasına yazır və <c>AutoUpdateWorker</c> onu tətbiq edir.
/// </para>
///
/// <para>
/// <b>Niyə buna ayrıca ekran YAZILMADI:</b> versiya reyestri (<c>IAppVersionStore</c>) hazırda
/// yalnız yaddaşdadır — vendor DB-si (<c>app_versions</c>) qoşulmayıb. Ekran yazsaydıq,
/// «yayımlandı» yazan, lakin proses bağlananda hər şeyi itirən bir səth yaranardı: bu, heç
/// bir ekrandan pisdir, çünki əməliyyatçı yayımın getdiyinə inanardı.
/// </para>
///
/// <para>
/// <b>Nə lazımdır:</b> vendor Postgres bağlantısı + <c>IAppVersionStore</c>-un real
/// implementasiyası. Ondan sonra bu use-case dəyişmədən ekrana bağlana bilər.
/// </para>
/// </summary>
public sealed class CanaryRolloutUseCase
{
    private readonly IAppVersionStore _versions;
    private readonly IAuditLog _audit;

    public CanaryRolloutUseCase(IAppVersionStore versions, IAuditLog audit)
    {
        _versions = versions;
        _audit = audit;
    }

    /// <summary>
    /// Yeni versiyanı seçilmiş tenant-lara nəşr edir.
    /// <para>
    /// <b>Batch D — Wave 13 D8 StoreScope integration (AllStores tələbi):</b> canary rollout Root
    /// deployment əməliyyatıdır — konseptual olaraq bütün tenant/mağazalara TƏSİR EDƏN qərar
    /// («bu versiyanı X tenant-a çatdır»). Store Manager və ya HR-in scope-u ilə çağırılması
    /// struktur olaraq mənasızdır: mağaza kəsiminin CI/CD deployment-inə təsiri yoxdur, əksinə,
    /// scope daralması buradan Root yolu ilə keçilməsini gizlədərdi (audit-də «Store Manager
    /// canary nəşr etdi» yalançı sətri gəlirdi).
    /// </para>
    /// </summary>
    public async Task<Guid> PublishAsync(
        StoreScope actorStoreScope,
        string versionTag, IReadOnlyCollection<Guid> targetTenants, Guid actorId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("canary.publish");
        return await PublishInternalAsync(versionTag, targetTenants, actorId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — canary rollout AllStores mütləq tələbdir.")]
    public Task<Guid> PublishAsync(string versionTag, IReadOnlyCollection<Guid> targetTenants, Guid actorId, CancellationToken ct = default) =>
        PublishInternalAsync(versionTag, targetTenants, actorId, ct);

    private async Task<Guid> PublishInternalAsync(string versionTag, IReadOnlyCollection<Guid> targetTenants, Guid actorId, CancellationToken ct)
    {
        if (targetTenants.Count == 0)
            throw new InvalidOperationException("Ən azı bir tenant seçilməlidir (canary üçün).");
        var id = await _versions.CreateAsync(versionTag, targetTenants, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"canary.published:{versionTag}:{targetTenants.Count}_tenants", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// Aktiv canary-ni rollback edir. Publish ilə eyni struktur qapı — <see cref="StoreScopeCategory.AllStores"/>
    /// tələb olunur; rollback deployment əməliyyatının simmetrik hissəsidir.
    /// </summary>
    public async Task<bool> RollbackAsync(
        StoreScope actorStoreScope,
        Guid versionId, string reason, Guid actorId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("canary.rollback");
        return await RollbackInternalAsync(versionId, reason, actorId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — canary rollout AllStores mütləq tələbdir.")]
    public Task<bool> RollbackAsync(Guid versionId, string reason, Guid actorId, CancellationToken ct = default) =>
        RollbackInternalAsync(versionId, reason, actorId, ct);

    private async Task<bool> RollbackInternalAsync(Guid versionId, string reason, Guid actorId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10)
        {
            // Rədd edilən cəhd də audit-ə düşür — sükutlu rədd forensika-nı sındırırdı.
            await _audit.WriteAsync($"canary.rollback_rejected:{versionId}:short_reason", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            return false;
        }
        var ok = await _versions.RollbackAsync(versionId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? $"canary.rolled_back:{versionId}:{reason}" : "canary.rollback_failed", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public interface IAppVersionStore
{
    Task<Guid> CreateAsync(string versionTag, IReadOnlyCollection<Guid> targetTenants, CancellationToken cancellationToken = default);
    Task<bool> RollbackAsync(Guid versionId, CancellationToken cancellationToken = default);
}
