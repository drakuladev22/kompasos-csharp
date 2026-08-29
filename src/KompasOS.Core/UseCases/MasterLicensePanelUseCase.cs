using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Vendor;

/// <summary>
/// SPEC bölmə 8 — Master License Panel əməliyyatları (yalnız Master Root, mTLS ilə).
/// <para>
/// <b>İkili audit yolu (yerli + uzaq) atomikdir:</b> hər əməliyyat həm tenant tərəfli <c>audit_logs</c>-a
/// (<see cref="IAuditLog"/>), həm də vendor tərəfli audit-ə (<see cref="IVendorAuditLog"/>) yazılır.
/// İstənilən audit yazısı istisna atsa əməliyyat GERİ QAYTARILIR — audit "istəyə bağlı" deyil, əməliyyatın
/// bir hissəsidir. Bu sinif istisnaları UDMUR, YUXARIYA buraxır.
/// </para>
/// <para>
/// <b>Ardıcıllıq:</b> (1) Master auth yoxlaması → (2) aqreqat mutasiyası → (3) SaveAsync (vendor DB) →
/// (4) uzaq vendor audit (IVendorAuditLog) → (5) yerli tenant audit (IAuditLog). 4 və ya 5 uğursuz olsa
/// istisna yuxarıya buraxılır; SaveAsync-in geri qaytarılması Infrastructure impl-inin öhdəsindədir
/// (tranzaksiyalı yazı).
/// </para>
/// </summary>
public sealed class MasterLicensePanelUseCase
{
    private readonly IVendorSubscriptionRepository _repo;
    private readonly IMasterAuthGuard _masterAuth;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _localAudit;
    private readonly IVendorAuditLog _vendorAudit;

    public MasterLicensePanelUseCase(
        IVendorSubscriptionRepository repo,
        IMasterAuthGuard masterAuth,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog localAudit,
        IVendorAuditLog vendorAudit)
    {
        _repo = repo;
        _masterAuth = masterAuth;
        _clock = clock;
        _events = events;
        _localAudit = localAudit;
        _vendorAudit = vendorAudit;
    }

    // ─────────────────────────── LIST ─────────────────────────── //

    /// <summary>Bütün tenant-ların status snapshot-u. Yalnız aqreqat sətrləri qaytarır.</summary>
    public async Task<IReadOnlyList<TenantSubscription>> ListTenantsAsync(
        Guid masterActorId, CancellationToken ct = default)
    {
        await EnsureMasterAsync(masterActorId, ct).ConfigureAwait(false);
        var tenants = await _repo.ListAllAsync(ct).ConfigureAwait(false);
        await WriteDualAuditAsync("master.tenants.listed", masterActorId, ct).ConfigureAwait(false);
        return tenants;
    }

    // ─────────────────────────── SET STATUS ─────────────────────────── //

    /// <summary>Bir tenant-ın subscription statusunu dəyişir (Kill-switch üçün ayrı metod).</summary>
    public async Task<MasterOperationResult> SetSubscriptionStatusAsync(
        Guid masterActorId, Guid tenantId, TenantSubscriptionStatus newStatus, string reason,
        CancellationToken ct = default)
    {
        await EnsureMasterAsync(masterActorId, ct).ConfigureAwait(false);
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new MasterOperationResult(MasterOperationOutcome.UntrustedClock, null);

        var subscription = await _repo.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (subscription is null)
            return new MasterOperationResult(MasterOperationOutcome.NotFound, null);

        try
        {
            subscription.SetStatus(newStatus, masterActorId, now, reason);
        }
        catch (InvalidOperationException ex)
        {
            await WriteDualAuditAsync($"master.status.invalid:{ex.Message}", masterActorId, ct).ConfigureAwait(false);
            return new MasterOperationResult(MasterOperationOutcome.InvalidState, subscription);
        }

        await _repo.SaveAsync(subscription, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(subscription.CollectEvents(), ct).ConfigureAwait(false);
        await WriteDualAuditAsync($"master.status.changed:{newStatus}:{tenantId}", masterActorId, ct)
            .ConfigureAwait(false);
        return new MasterOperationResult(MasterOperationOutcome.Ok, subscription);
    }

    // ─────────────────────────── FORCED UPDATE ─────────────────────────── //

    /// <summary>Verilmiş tenant-a məcburi versiya yeniləməsi əmri yayır.</summary>
    public async Task<MasterOperationResult> TriggerForcedUpdateAsync(
        Guid masterActorId, Guid tenantId, string targetVersion, DateTimeOffset forceRestartAt,
        CancellationToken ct = default)
    {
        await EnsureMasterAsync(masterActorId, ct).ConfigureAwait(false);
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new MasterOperationResult(MasterOperationOutcome.UntrustedClock, null);

        var subscription = await _repo.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (subscription is null)
            return new MasterOperationResult(MasterOperationOutcome.NotFound, null);

        UpdateBroadcast broadcast;
        try
        {
            broadcast = new UpdateBroadcast(
                Guid.NewGuid(), tenantId, targetVersion, now, forceRestartAt, masterActorId);
        }
        catch (InvalidOperationException)
        {
            return new MasterOperationResult(MasterOperationOutcome.InvalidState, subscription);
        }

        await _repo.SaveUpdateBroadcastAsync(broadcast, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(broadcast.CollectEvents(), ct).ConfigureAwait(false);
        await WriteDualAuditAsync($"master.forced_update:{targetVersion}:{tenantId}", masterActorId, ct)
            .ConfigureAwait(false);
        return new MasterOperationResult(MasterOperationOutcome.Ok, subscription);
    }

    // ─────────────────────────── KILL-SWITCH ─────────────────────────── //

    /// <summary>
    /// Kill-switch əmrini verir və audit sətrini uzaq vendor DB-də möhürləyir. Icranın özü
    /// (subscription.Status → KillSwitched) yalnız <see cref="ExecuteKillSwitchAsync"/> ilə
    /// <c>EffectiveAt</c> çatanda olur — konstruktor dörd şərti (səbəb, data-export URL,
    /// bildiriş pəncərəsi, audit möhürü) yoxlayır.
    /// </summary>
    public async Task<KillSwitchIssueResult> IssueKillSwitchAsync(
        Guid masterActorId, Guid tenantId, DateTimeOffset effectiveAt,
        string dataExportUrl, string reason, CancellationToken ct = default)
    {
        await EnsureMasterAsync(masterActorId, ct).ConfigureAwait(false);
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new KillSwitchIssueResult(MasterOperationOutcome.UntrustedClock, null);

        var subscription = await _repo.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (subscription is null)
            return new KillSwitchIssueResult(MasterOperationOutcome.NotFound, null);

        KillSwitchOrder order;
        try
        {
            order = new KillSwitchOrder(
                Guid.NewGuid(), tenantId, masterActorId, now, effectiveAt, reason, dataExportUrl);
        }
        catch (InvalidOperationException ex)
        {
            await WriteDualAuditAsync($"master.kill_switch.rejected:{ex.Message}", masterActorId, ct)
                .ConfigureAwait(false);
            return new KillSwitchIssueResult(MasterOperationOutcome.InvalidState, null);
        }

        // Şərt 4 — uzaq vendor DB-də audit sətrini möhürlə. Uğursuzluq halında istisna yuxarıya
        // buraxılır və əmr saxlanmır (audit əməliyyatın bir hissəsidir).
        await _vendorAudit.WriteImmutableAsync(
            $"master.kill_switch.sealed:{tenantId}:{effectiveAt:O}", masterActorId, ct)
            .ConfigureAwait(false);
        order.MarkAuditSealed(now);

        await _repo.SaveKillSwitchOrderAsync(order, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(order.CollectEvents(), ct).ConfigureAwait(false);
        await _localAudit.WriteAsync(
            $"master.kill_switch.issued:{tenantId}:{effectiveAt:O}", masterActorId, TenantScope.Root, ct)
            .ConfigureAwait(false);
        return new KillSwitchIssueResult(MasterOperationOutcome.Ok, order);
    }

    /// <summary>Effective vaxtı çatmış kill-switch əmrini icra edir (planlayıcı çağırır).</summary>
    public async Task<KillSwitchIssueResult> ExecuteKillSwitchAsync(
        Guid masterActorId, Guid orderId, CancellationToken ct = default)
    {
        await EnsureMasterAsync(masterActorId, ct).ConfigureAwait(false);
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new KillSwitchIssueResult(MasterOperationOutcome.UntrustedClock, null);

        var order = await _repo.GetKillSwitchOrderAsync(orderId, ct).ConfigureAwait(false);
        if (order is null)
            return new KillSwitchIssueResult(MasterOperationOutcome.NotFound, null);
        var subscription = await _repo.GetAsync(order.TenantId, ct).ConfigureAwait(false);
        if (subscription is null)
            return new KillSwitchIssueResult(MasterOperationOutcome.NotFound, null);

        try
        {
            order.Execute(subscription, now);
        }
        catch (InvalidOperationException)
        {
            return new KillSwitchIssueResult(MasterOperationOutcome.InvalidState, order);
        }

        await _repo.SaveAsync(subscription, ct).ConfigureAwait(false);
        await _repo.SaveKillSwitchOrderAsync(order, ct).ConfigureAwait(false);
        var events = new List<IDomainEvent>();
        events.AddRange(subscription.CollectEvents());
        events.AddRange(order.CollectEvents());
        await _events.DispatchAllAsync(events, ct).ConfigureAwait(false);
        await WriteDualAuditAsync($"master.kill_switch.executed:{order.TenantId}", masterActorId, ct)
            .ConfigureAwait(false);
        return new KillSwitchIssueResult(MasterOperationOutcome.Ok, order);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private async Task EnsureMasterAsync(Guid actorId, CancellationToken ct)
    {
        var isMaster = await _masterAuth.IsMasterActorAsync(actorId, ct).ConfigureAwait(false);
        if (!isMaster)
            throw new UnauthorizedAccessException(
                "Master License Panel-ə giriş yalnız Master aktoru üçün mümkündür (mTLS sertifikatı tələb olunur).");
    }

    private async Task WriteDualAuditAsync(string action, Guid actorId, CancellationToken ct)
    {
        // Sıra: əvvəl uzaq — nasazlıq halında yerli sətir yazılmasın (izləmə uçurumu yaranmasın).
        await _vendorAudit.WriteImmutableAsync(action, actorId, ct).ConfigureAwait(false);
        await _localAudit.WriteAsync(action, actorId, TenantScope.Root, ct).ConfigureAwait(false);
    }
}

public enum MasterOperationOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidState = 3,
}

public sealed record MasterOperationResult(
    MasterOperationOutcome Outcome, TenantSubscription? Subscription);

public sealed record KillSwitchIssueResult(
    MasterOperationOutcome Outcome, KillSwitchOrder? Order);

/// <summary>
/// SPEC bölmə 8 — Uzaq vendor DB-də immutable audit sətri portu.
/// <para>
/// <b>Niyə <see cref="IAuditLog"/>-dan AYRI:</b> yerli audit tenant DB-sinə yazır, bu isə MƏRKƏZI
/// vendor DB-sinə (mTLS). Master əməliyyatları hər iki yerdə iz buraxmalıdır — bunlar iki fərqli
/// tranzaksiya, iki fərqli fiziki bazadır. Sinif yanında saxlanır ki, use-case-lə asılılıq
/// açıq görünsün.
/// </para>
/// </summary>
public interface IVendorAuditLog
{
    Task WriteImmutableAsync(string action, Guid? masterActorId, CancellationToken ct = default);
}
