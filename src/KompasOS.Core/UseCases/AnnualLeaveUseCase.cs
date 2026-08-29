using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.AnnualLeave;

/// <summary>
/// SPEC Faza 4 — İllik məzuniyyət axını (Python <c>annual_leave.py</c> kompakt köçürməsi).
/// <para>
/// <b>Vacib qayda sırası (yarış həlli):</b>
/// <list type="number">
///   <item><see cref="EnsureDecidable"/> — self-approval + terminallıq yoxlaması</item>
///   <item><see cref="IAnnualLeaveRepository.ConsumeBalanceAsync"/> — şərti UPDATE (yarış qapağı)</item>
///   <item>Aqreqat mutasiyası (<c>Approve</c>/<c>ApproveAsSickLeave</c>)</item>
///   <item>Save + Dispatch + Audit</item>
/// </list>
/// Balans azaltması aqreqat mutasiyasından ƏVVƏLdir: yaddaşdakı obyekt «təsdiqlənmiş»,
/// bazadakı balans isə «azaldılmayıb» qalmasın deyə (Python-dakı ensure_decidable şərhi).
/// </para>
/// </summary>
public sealed class AnnualLeaveUseCase
{
    private readonly IAnnualLeaveRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public AnnualLeaveUseCase(
        IAnnualLeaveRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    // ─────────────────────────── SORĞU YARADILIŞI ─────────────────────────── //

    public async Task<AnnualLeaveResult> SubmitAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        // Aynı tarixlərdə üst-üstə düşən təsdiqlənmiş məzuniyyət varmı.
        var overlap = await _repo.FindOverlappingApprovedAsync(
            tenantId, employeeId, startDate, endDate, ct).ConfigureAwait(false);
        if (overlap is not null)
        {
            await _audit.WriteAsync("annual.submit.overlap", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.OverlapsApproved, overlap);
        }

        AnnualLeaveRequest request;
        try
        {
            request = new AnnualLeaveRequest(
                requestId: Guid.NewGuid(),
                tenantId: tenantId, employeeId: employeeId,
                startDate: startDate, endDate: endDate,
                createdAt: now);
        }
        catch (InvalidOperationException)
        {
            // endDate < startDate
            await _audit.WriteAsync("annual.submit.invalid_range", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidRange, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.submit.pending", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    // ─────────────────────────── APPROVE ─────────────────────────── //

    /// <summary>Təsdiqləyir və balansdan gün çıxarır. Sıra kritikdir — balansa toxunmadan öncə
    /// <see cref="AnnualLeaveRequest.EnsureDecidable"/> keçir; balans azaldıqdan SONRA aqreqat mutasiya edilir.</summary>
    public async Task<AnnualLeaveResult> ApproveAsync(
        Guid tenantId, Guid requestId, Guid approverId, decimal deductedDays,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        try
        {
            request.EnsureDecidable(approverId);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.approve.invalid_state_or_self", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        // Balans azaltması — şərti UPDATE. Balans kifayət etmirsə heç bir sətir dəyişmir.
        if (deductedDays > 0m)
        {
            var ok = await _repo.ConsumeBalanceAsync(
                tenantId, request.EmployeeId, request.StartDate.Year, deductedDays, ct)
                .ConfigureAwait(false);
            if (!ok)
            {
                await _audit.WriteAsync("annual.approve.balance_insufficient", approverId, TenantScope.Root, ct).ConfigureAwait(false);
                return new AnnualLeaveResult(AnnualLeaveOutcome.InsufficientBalance, request);
            }
        }

        try
        {
            request.Approve(approverId, now, deductedDays);
        }
        catch (InvalidOperationException)
        {
            // Bu vaxta qədər self/terminal qapıları keçib — negativ gün, yəni deductedDays < 0.
            if (deductedDays > 0m)
                await _repo.RestoreBalanceAsync(tenantId, request.EmployeeId, request.StartDate.Year, deductedDays, ct)
                    .ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.approve.granted", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    /// <summary>HR-5: xəstəlik icazəsi — balansdan gün ÇIXMIR, sənəd istinadı məcburidir.</summary>
    public async Task<AnnualLeaveResult> ApproveAsSickLeaveAsync(
        Guid tenantId, Guid requestId, Guid approverId, string documentReference,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        try
        {
            request.ApproveAsSickLeave(approverId, now, documentReference);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.sick.invalid", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.sick.approved", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    // ─────────────────────────── REJECT ─────────────────────────── //

    public async Task<AnnualLeaveResult> RejectAsync(
        Guid tenantId, Guid requestId, Guid approverId, string reason,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        try { request.Reject(approverId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.reject.invalid", approverId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.reject.done", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }

    // ─────────────────────────── CANCEL (BAŞLAMAMIŞ) ─────────────────────────── //

    public async Task<AnnualLeaveResult> CancelApprovedAsync(
        Guid tenantId, Guid requestId, Guid cancelledBy, string reason, DateOnly today,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnualLeaveResult(AnnualLeaveOutcome.UntrustedClock, null);

        var request = await _repo.GetByIdAsync(tenantId, requestId, ct).ConfigureAwait(false);
        if (request is null)
            return new AnnualLeaveResult(AnnualLeaveOutcome.NotFound, null);

        decimal restored;
        try { restored = request.CancelApproved(cancelledBy, now, reason, today); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("annual.cancel.invalid", cancelledBy, TenantScope.Root, ct).ConfigureAwait(false);
            return new AnnualLeaveResult(AnnualLeaveOutcome.InvalidState, request);
        }

        if (restored > 0m)
            await _repo.RestoreBalanceAsync(tenantId, request.EmployeeId, request.StartDate.Year, restored, ct)
                .ConfigureAwait(false);
        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("annual.cancel.done", cancelledBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new AnnualLeaveResult(AnnualLeaveOutcome.Ok, request);
    }
}

public enum AnnualLeaveOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidRange = 3,
    OverlapsApproved = 4,
    InvalidState = 5,
    InsufficientBalance = 6,
}

public sealed record AnnualLeaveResult(AnnualLeaveOutcome Outcome, AnnualLeaveRequest? Request);
