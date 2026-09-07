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
    private readonly ITenantLicenseWriter? _licenseWriter;

    /// <param name="licenseWriter">
    /// Müştərinin ÖZ bazasına yazan port. <c>null</c> ötürülə bilər — testlər və
    /// vendor DB-si qurulmamış mühitlər üçün. <b>Lakin null olduqda əməliyyat
    /// «yayımlanmadı» kimi qaytarılır</b>, sükutla «oldu» sayılmır: müştəri tərəfi
    /// lisenziyanı öz bazasından oxuyur və vendor sətri onun üçün görünmür.
    /// </param>
    public MasterLicensePanelUseCase(
        IVendorSubscriptionRepository repo,
        IMasterAuthGuard masterAuth,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog localAudit,
        IVendorAuditLog vendorAudit,
        ITenantLicenseWriter? licenseWriter = null)
    {
        _repo = repo;
        _masterAuth = masterAuth;
        _clock = clock;
        _events = events;
        _localAudit = localAudit;
        _vendorAudit = vendorAudit;
        _licenseWriter = licenseWriter;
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

        // ZƏNCİRİN SON HALQASI. Vendor sətrini dəyişmək TƏK BAŞINA heç nə etmir —
        // müştəri tətbiqi lisenziyanı ÖZ bazasından (`kompasos.license_tenants`)
        // oxuyur. Bu addım olmadan paneldə «bloklandı» yazılır, müştəri isə
        // işləməyə davam edirdi.
        var push = await PushToTenantAsync(subscription, reason, masterActorId, ct).ConfigureAwait(false);
        return new MasterOperationResult(MasterOperationOutcome.Ok, subscription, push);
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

        // Kill-switch İCRASI müştəri tərəfində görünməlidir — əks halda «icra olundu»
        // yalnız vendor bazasında qalar və müştəri normal işləməyə davam edərdi.
        var push = await PushToTenantAsync(subscription, order.Reason, masterActorId, ct)
            .ConfigureAwait(false);
        return new KillSwitchIssueResult(MasterOperationOutcome.Ok, order, push);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    /// <summary>
    /// Abunəlik vəziyyətini müştərinin öz bazasına yayır.
    ///
    /// <para>
    /// <b>İstisna udulmur, lakin əməliyyatı da dağıtmır:</b> port özü şəbəkə xətasını
    /// <c>Queued</c> kimi qaytarır (əlçatmaz müştəri gözlənilən haldır). Buraya
    /// çatan istisna isə real proqram xətasıdır və yuxarıya buraxılır — sükutla
    /// udmaq panelin «oldu» deməsi ilə eyni yalan olardı.
    /// </para>
    /// </summary>
    private async Task<TenantLicensePushResult> PushToTenantAsync(
        TenantSubscription subscription, string reason, Guid actorId, CancellationToken ct)
    {
        if (_licenseWriter is null)
        {
            return new TenantLicensePushResult(
                TenantLicensePushOutcome.NoEndpoint,
                "Müştəri bazasına yazma qurulmayıb — vendor DB-si konfiqurasiya olunmalıdır.");
        }

        var state = MapToTenantState(subscription.Status);
        var push = new TenantLicensePush(
            subscription.TenantId, state, subscription.NextCheckAt,
            subscription.GraceDays, reason, actorId);

        var result = await _licenseWriter.PushAsync(push, ct).ConfigureAwait(false);
        await _localAudit.WriteAsync(
            $"master.license.push:{subscription.TenantId}:{result.Outcome}", actorId, TenantScope.Root, ct)
            .ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Vendor abunəliyinin BEŞ vəziyyəti → müştəri bazasının ÜÇ enum dəyəri.
    ///
    /// <para>
    /// <b>Niyə <c>Expired</c> «deaktiv» DEYİL:</b> müddəti bitmiş lisenziya güzəşt
    /// pəncərəsi ilə birlikdə işləyir — müştəri tərəfi <c>expires_at</c> +
    /// <c>grace_period_days</c> hesabını özü aparır. <c>DEAKTIV</c> yazsaydıq güzəşt
    /// pəncərəsi HEÇ VAXT işləməzdi və ödəniş gecikən müştəri dərhal bağlanardı.
    /// </para>
    /// </summary>
    internal static TenantLicenseState MapToTenantState(TenantSubscriptionStatus status) => status switch
    {
        TenantSubscriptionStatus.Active => TenantLicenseState.Active,
        TenantSubscriptionStatus.Grace => TenantLicenseState.PaymentPending,
        TenantSubscriptionStatus.Expired => TenantLicenseState.PaymentPending,
        TenantSubscriptionStatus.Blocked => TenantLicenseState.Deactivated,
        TenantSubscriptionStatus.KillSwitched => TenantLicenseState.Deactivated,
        // Yeni vəziyyət əlavə olunsa FAIL-CLOSED: naməlum statusu «aktiv» saymaq
        // bloklanmış müştərini işlək saxlayardı.
        _ => TenantLicenseState.Deactivated,
    };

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

/// <param name="Outcome">Vendor tərəfindəki əməliyyatın nəticəsi.</param>
/// <param name="Subscription">Dəyişikliyi əks etdirən abunəlik.</param>
/// <param name="TenantPush">
/// Müştərinin ÖZ bazasına yazının nəticəsi. <c>null</c> — bu əməliyyat müştəri
/// bazasına toxunmur (məs. siyahı, məcburi yeniləmə). Dolu olduqda çağıran onu
/// istifadəçiyə GÖSTƏRMƏLİDİR: «vendor tərəfdə yazıldı» ilə «müştəridə qüvvəyə
/// mindi» eyni şey deyil.
/// </param>
public sealed record MasterOperationResult(
    MasterOperationOutcome Outcome,
    TenantSubscription? Subscription,
    TenantLicensePushResult? TenantPush = null);

public sealed record KillSwitchIssueResult(
    MasterOperationOutcome Outcome,
    KillSwitchOrder? Order,
    TenantLicensePushResult? TenantPush = null);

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
