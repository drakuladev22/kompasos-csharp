using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.WhatsNew;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.WhatsNew;

/// <summary>
/// SPEC v2 Faza 8.2 — "Nə Yeni?" dəyişiklik-jurnalı (Python <c>whats_new.py</c> köçürməsi).
/// Nəşr YALNIZ Root; fetch hər işçi üçün rol-hədəfi VƏ artıq rədd etdiyi qeydləri süzür.
/// </summary>
public sealed class WhatsNewUseCase
{
    private readonly IWhatsNewRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// #61 — <c>can_publish_whats_new</c> / <c>can_view_whats_new</c> qapıları.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> hər iki bayraq kataloqda vardı və seed-də Root/CEO-ya verilirdi,
    /// LAKİN kod onlara heç vaxt baxmırdı — nəşr yolunda SƏRT <c>actorRole != Root</c>
    /// yoxlaması vardı. Yəni kataloq CEO-ya nəşr hüququ verdiyini deyirdi, kod isə onu
    /// bloklayırdı: bayraq mənasız idi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə rol yoxlaması bayraqla ƏVƏZLƏNDİ, əlavə edilmədi:</b> ikisi birlikdə
    /// qalsaydı, bayraq yenə heç nə etməzdi (Root onsuz da hər şeyə icazəlidir) və kataloq
    /// yalan danışmağa davam edərdi. CLAUDE.md §5: icazənin mənbəyi kataloqdur.
    /// Bu, struktur zəmanət DEYİL — nəşr anti-fraud vəzifə ayrılığına aid deyil.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    public WhatsNewUseCase(
        IWhatsNewRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        IPermissionService permissions)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>
    /// İdarəetmə ekranının siyahısı — arxivləşdirilmişlər DAXİL.
    ///
    /// <para>
    /// <see cref="FetchForEmployeeAsync"/>-dən FƏRQLİDİR: orada işçi öz görünüşünü alır
    /// (rol hədəfi + rədd etdikləri süzülür və icazə tələb OLUNMUR), burada isə admin
    /// bütün qeydləri idarə etmək üçün görür.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<WhatsNewEntry>> ListForAdminAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, Permission.CanViewWhatsNew, "whatsnew.list", ct)
            .ConfigureAwait(false);
        return await _repo.ListActiveAsync(scope.TenantId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Qeydi arxivləşdirir — sətir SİLİNMİR, yeni oxucular artıq görmür.
    ///
    /// <para>
    /// <b>Niyə silmə yoxdur:</b> dəyişiklik jurnalı tarixdir; silinmiş qeyd «bu funksiya nə
    /// vaxt gəldi?» sualını cavabsız qoyardı. Aqreqat da yalnız <c>Deactivate</c> daşıyır.
    /// </para>
    /// </summary>
    public async Task<WhatsNewEntry> DeactivateAsync(
        TenantScope scope, Guid actorId, Guid entryId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, Permission.CanPublishWhatsNew, "whatsnew.deactivate", ct)
            .ConfigureAwait(false);

        var entry = await _repo.GetByIdAsync(scope.TenantId, entryId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Versiya qeydi tapılmadı: {entryId}");

        entry.Deactivate();
        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"whatsnew.deactivated:{entry.VersionLabel}", actorId, scope, ct)
            .ConfigureAwait(false);
        return entry;
    }

    /// <summary>Fail-closed qapı; rədd edilən cəhd audit-ə yazılır.</summary>
    private async Task RequireAsync(
        TenantScope scope, Guid actorId, Permission permission, string operation, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, permission, ct).ConfigureAwait(false))
            return;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            $"Bu əməliyyat üçün `{PermissionCatalog.DbKey(permission)}` icazəsi tələb olunur.");
    }

    /// <summary>
    /// Yeni versiya qeydi nəşr edir. <paramref name="actorRole"/> yoxlaması Strict Hierarchy
    /// Guard-a AİD DEYİL — bu, sırf YAZMA səlahiyyətidir (SPEC: "Root panelindən mətn-əlavə
    /// edilə bilən"), ona görə <c>RoleGuard.CanActOn</c> əvəzinə birbaşa rol bərabərliyi
    /// yoxlanılır.
    /// </summary>
    public async Task<WhatsNewEntry> PublishAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, SystemRole actorRole,
        string versionLabel, string titleAz, string bodyAz,
        IReadOnlyCollection<SystemRole>? targetRoles = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        // Wave 13 D9: WhatsNew nəşri şəbəkə-səviyyəli dəyişiklik-jurnalıdır — Root scope-u onsuz
        // da AllStores; scope struktur qapağı ROL yoxlamasından öndə gəlir (audit sıralaması üçün).
        actorStoreScope.AssertAllStores("whatsnew.publish");
        return await PublishInternalAsync(tenantId, actorId, actorRole, versionLabel, titleAz, bodyAz, targetRoles, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — WhatsNew nəşri AllStores mütləq tələbdir.")]
    public Task<WhatsNewEntry> PublishAsync(
        Guid tenantId, Guid actorId, SystemRole actorRole,
        string versionLabel, string titleAz, string bodyAz,
        IReadOnlyCollection<SystemRole>? targetRoles = null,
        CancellationToken ct = default) =>
        PublishInternalAsync(tenantId, actorId, actorRole, versionLabel, titleAz, bodyAz, targetRoles, ct);

    private async Task<WhatsNewEntry> PublishInternalAsync(
        Guid tenantId, Guid actorId, SystemRole actorRole,
        string versionLabel, string titleAz, string bodyAz,
        IReadOnlyCollection<SystemRole>? targetRoles,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        // İcazənin mənbəyi KATALOQDUR (bax sinifdəki `_permissions` şərhi): əvvəlki sərt
        // `actorRole != Root` yoxlaması `can_publish_whats_new` bayrağını mənasız edirdi.
        // `actorRole` parametri imzada QALIR — çağıranlar onu ötürür və gələcəkdə rol-əsaslı
        // əlavə qayda lazım olsa imza dəyişməyəcək.
        if (!await _permissions
            .HasPermissionAsync(auditScope, actorId, Permission.CanPublishWhatsNew, ct)
            .ConfigureAwait(false))
        {
            await _audit.WriteAsync("whatsnew.publish.denied", actorId, auditScope, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException(
                "Versiya qeydi nəşri üçün `can_publish_whats_new` icazəsi tələb olunur.");
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — nəşr dayandırıldı.");

        var entry = new WhatsNewEntry(
            Guid.NewGuid(), tenantId, actorId, versionLabel, titleAz, bodyAz,
            targetRoles ?? Array.Empty<SystemRole>(), now);

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(entry.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"whatsnew.published:{entry.VersionLabel}", actorId, auditScope, ct).ConfigureAwait(false);
        return entry;
    }

    /// <summary>
    /// Bir işçi üçün görünən, hələ rədd edilməmiş aktiv qeydlər. İKİ süzgəc: rol-hədəfi
    /// (<see cref="WhatsNewEntry.VisibleTo"/>) VƏ artıq rədd edilmiş qeydlərin çıxarılması
    /// (<c>whats_new_dismissals</c>) — "yazdığım qeyd haradadır?" (Root özü) sualının
    /// cavabsız qalmaması üçün Root da bu metodla öz nəşrlərini görə bilir.
    /// </summary>
    public async Task<IReadOnlyList<WhatsNewEntry>> FetchForEmployeeAsync(
        Guid tenantId, Guid employeeId, SystemRole employeeRole, CancellationToken ct = default)
    {
        var active = await _repo.ListActiveAsync(tenantId, ct).ConfigureAwait(false);
        var dismissed = await _repo.GetDismissedEntryIdsAsync(tenantId, employeeId, ct).ConfigureAwait(false);

        var visible = new List<WhatsNewEntry>();
        foreach (var entry in active)
        {
            if (!entry.VisibleTo(employeeRole)) continue;
            if (dismissed.Contains(entry.Id)) continue;
            visible.Add(entry);
        }
        return visible;
    }

    /// <summary>İşçi bir qeydi FƏRDİ olaraq rədd edir — digər işçilər hələ görür.</summary>
    public async Task DismissAsync(
        Guid tenantId, Guid entryId, Guid employeeId, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — rədd əməliyyatı dayandırıldı.");

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null)
            throw new InvalidOperationException($"Versiya qeydi tapılmadı: {entryId}");

        entry.Dismiss(employeeId, now);
        await _repo.SaveDismissalAsync(tenantId, entryId, employeeId, now, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(entry.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("whatsnew.dismissed", employeeId, auditScope, ct).ConfigureAwait(false);
    }
}

/// <summary>SPEC v2 Faza 8.2 — <see cref="WhatsNewEntry"/> + fərdi rədd sətirləri portu.</summary>
public interface IWhatsNewRepository
{
    Task SaveAsync(WhatsNewEntry entry, CancellationToken cancellationToken = default);
    Task<WhatsNewEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WhatsNewEntry>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary><c>whats_new_dismissals</c> sətri — FƏRDİ, entry-nin özünə yazılmır.</summary>
    Task SaveDismissalAsync(Guid tenantId, Guid entryId, Guid employeeId, DateTimeOffset dismissedAt, CancellationToken cancellationToken = default);

    /// <summary>Bu işçinin artıq rədd etdiyi qeydlərin ID dəsti.</summary>
    Task<IReadOnlySet<Guid>> GetDismissedEntryIdsAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default);
}
