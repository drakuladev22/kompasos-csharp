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

    public BreakGlassUseCase(
        IBreakGlassRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    // ─────────────────────────── SORĞU ─────────────────────────── //

    /// <summary>Ehtiyat-admin fövqəladə giriş sorğusu göndərir.</summary>
    public async Task<BreakGlassResult> RequestGrantAsync(
        Guid tenantId, Guid requesterId, string reason,
        int approvalWindowMinutes, int maxGrantsPerMonth,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("bg.request.untrusted_clock", requesterId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);
        }

        // Qayda 1: sorğu verən trustee olmalıdır (Root sonra əlavə edə bilməz).
        var trustee = await _repo.FindActiveTrusteeAsync(tenantId, requesterId, ct).ConfigureAwait(false);
        if (trustee is null)
        {
            await _audit.WriteAsync("bg.request.not_trustee", requesterId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.NotTrustee, null);
        }

        // Aylıq tavan (BREAK_GLASS_MAX_GRANTS_PER_MONTH).
        var approvedThisMonth = await _repo.CountApprovedGrantsInMonthAsync(
            tenantId, requesterId, now.Year, now.Month, ct).ConfigureAwait(false);
        if (approvedThisMonth >= maxGrantsPerMonth)
        {
            await _audit.WriteAsync("bg.request.monthly_cap_exceeded", requesterId, TenantScope.Root, ct).ConfigureAwait(false);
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
            await _audit.WriteAsync("bg.request.invalid_reason", requesterId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidReason, null);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.request.created", requesterId, TenantScope.Root, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }

    // ─────────────────────────── APPROVE / REJECT ─────────────────────────── //

    /// <summary>İkinci-etibarlı şəxs sorğunu təsdiqləyir — vaxt təsdiq anından başlayır.</summary>
    public async Task<BreakGlassResult> ApproveGrantAsync(
        Guid tenantId, Guid grantId, Guid approverId, int durationMinutes,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("bg.approve.untrusted_clock", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);
        }

        // Təsdiqləyən də trustee olmalıdır (kimin təsdiqlədiyinin auditə düşməsi üçün).
        var approverTrustee = await _repo.FindActiveTrusteeAsync(tenantId, approverId, ct).ConfigureAwait(false);
        if (approverTrustee is null)
        {
            await _audit.WriteAsync("bg.approve.approver_not_trustee", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.NotTrustee, null);
        }

        var grant = await _repo.GetGrantAsync(tenantId, grantId, ct).ConfigureAwait(false);
        if (grant is null)
        {
            await _audit.WriteAsync("bg.approve.not_found", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.NotFound, null);
        }

        try
        {
            grant.Approve(approverId, now, durationMinutes);
        }
        catch (InvalidOperationException)
        {
            // Self-approve, artıq qərara bağlanmış, təsdiq pəncərəsi bağlanmış.
            await _audit.WriteAsync("bg.approve.invalid_state", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidState, grant);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new BreakGlassResult(BreakGlassOutcome.InvalidDuration, grant);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.approve.granted", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }

    public async Task<BreakGlassResult> RejectGrantAsync(
        Guid tenantId, Guid grantId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);

        var grant = await _repo.GetGrantAsync(tenantId, grantId, ct).ConfigureAwait(false);
        if (grant is null) return new BreakGlassResult(BreakGlassOutcome.NotFound, null);

        try { grant.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("bg.reject.invalid_state", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidState, grant);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.reject.recorded", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new BreakGlassResult(BreakGlassOutcome.Ok, grant);
    }

    // ─────────────────────────── REVOKE (ROOT QAYIDIŞI) ─────────────────────────── //

    /// <summary>Root qayıdıb aktiv səlahiyyəti vaxtından əvvəl dayandırır.</summary>
    public async Task<BreakGlassResult> RevokeGrantAsync(
        Guid tenantId, Guid grantId, Guid rootId, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new BreakGlassResult(BreakGlassOutcome.UntrustedClock, null);

        var grant = await _repo.GetGrantAsync(tenantId, grantId, ct).ConfigureAwait(false);
        if (grant is null) return new BreakGlassResult(BreakGlassOutcome.NotFound, null);

        try { grant.Revoke(rootId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("bg.revoke.invalid_state", rootId, TenantScope.Root, ct).ConfigureAwait(false);
            return new BreakGlassResult(BreakGlassOutcome.InvalidState, grant);
        }

        await _repo.SaveGrantAsync(grant, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(grant.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("bg.revoke.done", rootId, TenantScope.Root, ct).ConfigureAwait(false);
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
