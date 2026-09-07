using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.BreakGlass;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.BreakGlass;

/// <summary>
/// SPEC v2 Faza 5.4 — Fövqəladə giriş axını (Python <c>break_glass.py</c> köçürməsi, kompakt).
/// <para>
/// <b>Üç struktur qayda:</b>
/// (1) Sorğu verən əvvəlcədən təyin edilmiş ehtiyat-admin olmalıdır (Root sonra əlavə edə bilməz);
/// (2) İkinci şəxs sorğuçunun ÖZÜ ola bilməz (Domain aqreqatında yoxlanılır);
/// (3) Səlahiyyət vaxt-məhduddur və UZADILA BİLMİR — YENİ sorğu verilir və aylıq tavana düşür.
/// </para>
/// </summary>
public sealed class BreakGlassUseCase
{
    private readonly IBreakGlassRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// #61 — Break-Glass icazə qapıları.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>can_manage_break_glass</c> və <c>can_approve_break_glass</c>
    /// kataloqda VARDI, lakin bütün kod bazasında onlara BİR DƏFƏ də baxılmırdı — yeganə qapı
    /// <see cref="StoreScope.AssertAllStores"/> idi. Yəni «bütün adminlər kilidlənəndə
    /// fövqəladə giriş» mexanizminin təsdiq pilləsini AllStores scope-lu istənilən aktor
    /// keçə bilərdi; iki nəfərlik nəzarət (dual control) struktur olaraq yox idi.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    public BreakGlassUseCase(
        IBreakGlassRepository repo, IServerClock clock,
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
    /// Ekran siyahısı. Qapı İKİ bayraqdan BİRİdir: idarə edən (Root) də, təsdiqləyən
    /// (etibarlı şəxs) də eyni siyahıya baxmalıdır — əks halda təsdiqçi öz növbəsini görməzdi.
    /// </summary>
    public async Task<IReadOnlyList<BreakGlassGrant>> ListGrantsAsync(
        TenantScope scope, Guid actorId, bool openOnly = true, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var manage = await _permissions
            .HasPermissionAsync(scope, actorId, Permission.CanManageBreakGlass, ct).ConfigureAwait(false);
        var approve = manage || await _permissions
            .HasPermissionAsync(scope, actorId, Permission.CanApproveBreakGlass, ct).ConfigureAwait(false);

        if (!approve)
        {
            await _audit.WriteAsync("bg.list.denied", actorId, scope, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException(
                "Break-Glass siyahısı üçün `can_manage_break_glass` və ya `can_approve_break_glass` " +
                "icazəsi tələb olunur.");
        }

        return await _repo.ListGrantsAsync(scope.TenantId, openOnly, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Etibarlı şəxslər — yalnız idarəçi görür (kimin fövqəladə açarı var siyahısıdır).</summary>
    public async Task<IReadOnlyList<BreakGlassTrustee>> ListTrusteesAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, Permission.CanManageBreakGlass, "bg.trustees", ct)
            .ConfigureAwait(false);
        return await _repo.ListTrusteesAsync(scope.TenantId, ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Fail-closed icazə qapısı. Rədd edilən cəhd audit-ə yazılır: fövqəladə giriş cəhdi
    /// təhlükəsizlik hadisəsidir və sükutla itməməlidir.
    /// </summary>
    private async Task RequireAsync(
        TenantScope scope, Guid actorId, Permission permission, string operation, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, permission, ct).ConfigureAwait(false))
            return;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            $"Bu əməliyyat üçün `{PermissionCatalog.DbKey(permission)}` icazəsi tələb olunur.");
    }

    // ─────────────────────────── SORĞU ─────────────────────────── //

    /// <summary>Ehtiyat-admin fövqəladə giriş sorğusu göndərir.
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration (AllStores tələbi):</b> Break-Glass
    /// Root-səviyyəli fövqəladə hal proseduresidir — Store Manager scope-u ilə çağırılması
    /// struktur olaraq mənasızdır (trustee siyahısı onsuz da Root tərəfindən əvvəlcədən
    /// təyin olunub). Scope struktur ikinci qatdır: SEC anti-fraud vəzifə ayrılığı ilə
    /// paralel (bax [[fraud-detection]]).
    /// </para>
    /// </summary>
    public async Task<BreakGlassResult> RequestGrantAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid requesterId, string reason,
        int approvalWindowMinutes, int maxGrantsPerMonth,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("bg.request");
        return await RequestGrantInternalAsync(tenantId, requesterId, reason, approvalWindowMinutes, maxGrantsPerMonth, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — Break-Glass AllStores mütləq tələbdir.")]
    public Task<BreakGlassResult> RequestGrantAsync(
        Guid tenantId, Guid requesterId, string reason,
        int approvalWindowMinutes, int maxGrantsPerMonth,
        CancellationToken ct = default) =>
        RequestGrantInternalAsync(tenantId, requesterId, reason, approvalWindowMinutes, maxGrantsPerMonth, ct);

    private async Task<BreakGlassResult> RequestGrantInternalAsync(
        Guid tenantId, Guid requesterId, string reason,
        int approvalWindowMinutes, int maxGrantsPerMonth,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("bg.request.untrusted_clock", requesterId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);
        }

        // Qayda 1: sorğu verən trustee olmalıdır (Root sonra əlavə edə bilməz).
        var trustee = await _repo.FindActiveTrusteeAsync(tenantId, requesterId, ct).ConfigureAwait(false);
        if (trustee is null)
        {
            await _audit.WriteAsync("bg.request.not_trustee", requesterId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.NotTrustee, null);
        }

        // Aylıq tavan (BREAK_GLASS_MAX_GRANTS_PER_MONTH).
        var approvedThisMonth = await _repo.CountApprovedGrantsInMonthAsync(
            tenantId, requesterId, now.Year, now.Month, ct).ConfigureAwait(false);
        if (approvedThisMonth >= maxGrantsPerMonth)
        {
            await _audit.WriteAsync("bg.request.monthly_cap_exceeded", requesterId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.MonthlyCapExceeded, null);
        }

        BreakGlassGrant grant;
        try
        {
            grant = new BreakGlassGrant(
                grantId: Guid.NewGuid(),
                tenantId: tenantId,
                requestedBy: requesterId,
                reason: reason,
                requestedAt: now,
                approvalExpiresAt: now.AddMinutes(approvalWindowMinutes));
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("bg.request.invalid_reason", requesterId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidReason, null);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.request.created", requesterId, auditScope, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }

    // ─────────────────────────── APPROVE / REJECT ─────────────────────────── //

    /// <summary>İkinci-etibarlı şəxs sorğunu təsdiqləyir — vaxt təsdiq anından başlayır.
    /// <para>Wave 13 D9: AllStores tələbi.</para></summary>
    public async Task<BreakGlassResult> ApproveGrantAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid grantId, Guid approverId, int durationMinutes,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("bg.approve");
        await RequireAsync(TenantScope.Create(tenantId), approverId,
                           Permission.CanApproveBreakGlass, "bg.approve", ct).ConfigureAwait(false);
        return await ApproveGrantInternalAsync(tenantId, grantId, approverId, durationMinutes, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — Break-Glass AllStores mütləq tələbdir.")]
    public Task<BreakGlassResult> ApproveGrantAsync(
        Guid tenantId, Guid grantId, Guid approverId, int durationMinutes,
        CancellationToken ct = default) =>
        ApproveGrantInternalAsync(tenantId, grantId, approverId, durationMinutes, ct);

    private async Task<BreakGlassResult> ApproveGrantInternalAsync(
        Guid tenantId, Guid grantId, Guid approverId, int durationMinutes,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("bg.approve.untrusted_clock", approverId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);
        }

        // Təsdiqləyən də trustee olmalıdır (kimin təsdiqlədiyinin auditə düşməsi üçün).
        var approverTrustee = await _repo.FindActiveTrusteeAsync(tenantId, approverId, ct).ConfigureAwait(false);
        if (approverTrustee is null)
        {
            await _audit.WriteAsync("bg.approve.approver_not_trustee", approverId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.NotTrustee, null);
        }

        var grant = await _repo.GetGrantAsync(tenantId, grantId, ct).ConfigureAwait(false);
        if (grant is null)
        {
            await _audit.WriteAsync("bg.approve.not_found", approverId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.NotFound, null);
        }

        try
        {
            grant.Approve(approverId, now, durationMinutes);
        }
        catch (InvalidOperationException)
        {
            // Self-approve, artıq qərara bağlanmış, təsdiq pəncərəsi bağlanmış.
            await _audit.WriteAsync("bg.approve.invalid_state", approverId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidState, grant);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new BreakGlassResult(BreakGlassOutcome.InvalidDuration, grant);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.approve.granted", approverId, auditScope, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }

    /// <summary>Wave 13 D9: AllStores tələbi.</summary>
    public async Task<BreakGlassResult> RejectGrantAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid grantId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("bg.reject");
        await RequireAsync(TenantScope.Create(tenantId), approverId,
                           Permission.CanApproveBreakGlass, "bg.reject", ct).ConfigureAwait(false);
        return await RejectGrantInternalAsync(tenantId, grantId, approverId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — Break-Glass AllStores mütləq tələbdir.")]
    public Task<BreakGlassResult> RejectGrantAsync(
        Guid tenantId, Guid grantId, Guid approverId, string reason,
        CancellationToken ct = default) =>
        RejectGrantInternalAsync(tenantId, grantId, approverId, reason, ct);

    private async Task<BreakGlassResult> RejectGrantInternalAsync(
        Guid tenantId, Guid grantId, Guid approverId, string reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);

        var grant = await _repo.GetGrantAsync(tenantId, grantId, ct).ConfigureAwait(false);
        if (grant is null) return new BreakGlassResult(BreakGlassOutcome.NotFound, null);

        try { grant.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("bg.reject.invalid_state", approverId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidState, grant);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.reject.recorded", approverId, auditScope, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }

    // ─────────────────────────── REVOKE (ROOT QAYIDIŞI) ─────────────────────────── //

    /// <summary>Root qayıdıb aktiv səlahiyyəti vaxtından əvvəl dayandırır.
    /// <para>Wave 13 D9: AllStores tələbi.</para></summary>
    public async Task<BreakGlassResult> RevokeGrantAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid grantId, Guid rootId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("bg.revoke");
        await RequireAsync(TenantScope.Create(tenantId), rootId,
                           Permission.CanManageBreakGlass, "bg.revoke", ct).ConfigureAwait(false);
        return await RevokeGrantInternalAsync(tenantId, grantId, rootId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — Break-Glass AllStores mütləq tələbdir.")]
    public Task<BreakGlassResult> RevokeGrantAsync(
        Guid tenantId, Guid grantId, Guid rootId, string reason,
        CancellationToken ct = default) =>
        RevokeGrantInternalAsync(tenantId, grantId, rootId, reason, ct);

    private async Task<BreakGlassResult> RevokeGrantInternalAsync(
        Guid tenantId, Guid grantId, Guid rootId, string reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);

        var grant = await _repo.GetGrantAsync(tenantId, grantId, ct).ConfigureAwait(false);
        if (grant is null) return new BreakGlassResult(BreakGlassOutcome.NotFound, null);

        try { grant.Revoke(rootId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("bg.revoke.invalid_state", rootId, auditScope, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidState, grant);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.revoke.done", rootId, auditScope, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }
}

public enum BreakGlassOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotTrustee = 2,
    MonthlyCapExceeded = 3,
    InvalidReason = 4,
    NotFound = 5,
    InvalidState = 6,
    InvalidDuration = 7,
}

public sealed record BreakGlassResult(BreakGlassOutcome Outcome, BreakGlassGrant? Grant);
