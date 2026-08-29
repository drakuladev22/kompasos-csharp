using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;   // IServerClock, IAuditLog, TimeTrustLevel
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Leaves;

// TimeTrustLevel Domain.Attendance-də, IServerClock/IAuditLog/IDomainEventDispatcher
// UseCases və Interfaces namespace-lərində — using-lər yuxarıda.
// Ayrı namespace-i seçdik ki, KompasOS.Core.UseCases.LeaveRequest DTO ilə
// Domain.Leaves.LeaveRequest aqreqatı arasında ambigüousluq olmasın (naming toqquşması).

/// <summary>
/// SPEC bölmə 1, 4 — 3-STEP LEAVE VERIFICATION use case (Python <c>leave_verification.py</c>
/// 1218 sətrin nüvə köçürməsi).
/// <para>
/// <b>SAGA QAYDASI (bölmə 1):</b> STEP 3 çox-aqreqatlı əməliyyatdır (leave + fine + audit).
/// Bu kompakt versiyada zəncir sadəcə: doğrula → save → dispatch → audit; kompensasiya
/// gələcək iterasiyada (fine yaradan `FineIssuanceUseCase`-a birləşdirilir).
/// </para>
/// <para>
/// <b>NTP QAYDASI (bölmə 2):</b> saat sürüşməsi 60 saniyəni keçirsə vaxt-kritik əməliyyatlar
/// bloklanır — <see cref="IServerClock"/>-un <see cref="TimeTrustLevel.Untrusted"/> cavabı.
/// </para>
/// <para>
/// <b>M-3 CƏRİMƏ BAZASI:</b> Gecikmə <c>actual_return_time</c>-dan hesablanır — operator klikinə
/// görə YOX. Zəncir <c>LeaveRequest.ResolvedReturnTime</c>-dədir.
/// </para>
/// </summary>
public sealed class LeaveVerificationUseCase
{
    private readonly ILeaveRequestRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public LeaveVerificationUseCase(
        ILeaveRequestRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    // ─────────────────────────── STEP 1 ─────────────────────────── //

    /// <summary>STEP 1 — [İcazə İstəyirəm]. Yalnız 🟢 Mağazada statusundan; işçinin AÇIQ icazəsi olmamalıdır.</summary>
    public async Task<LeaveOpenResult> OpenLeaveAsync(
        Guid tenantId, Guid employeeId, Guid storeId, bool employeeIsInStore,
        Guid? leaveTypeId = null, int allowanceMinutes = 0,
        CancellationToken ct = default)
    {
        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.step1.untrusted_clock", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        // İşçinin AÇIQ icazəsi varmı — təkrarlanma bloklanır (LeaveStatus.IsOpen()).
        var existing = await _repo.GetOpenForEmployeeAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            await _audit.WriteAsync("leave.step1.already_open", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.AlreadyOpen, existing);
        }

        KompasOS.Core.Domain.Leaves.LeaveRequest request;
        try
        {
            request = KompasOS.Core.Domain.Leaves.LeaveRequest.Open(
                requestId: Guid.NewGuid(),
                tenantId: tenantId, employeeId: employeeId, storeId: storeId,
                requestedTime: serverTime, employeeIsInStore: employeeIsInStore,
                leaveTypeId: leaveTypeId, allowanceMinutes: allowanceMinutes,
                ntpVerified: trust == TimeTrustLevel.ServerVerified);
        }
        catch (InvalidOperationException)
        {
            // Aqreqat qadağası (məs. Mağazada deyil) — sükutla susdurulmur.
            await _audit.WriteAsync("leave.step1.not_in_store", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.NotInStore, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step1.opened", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new LeaveOpenResult(LeaveVerificationOutcome.Ok, request);
    }

    // ─────────────────────────── STEP 2 ─────────────────────────── //

    /// <summary>STEP 2 — [Mən Qayıtdım]. Yalnız 🔵 halından. NTP-yə qarşı yoxlanılmış vaxtla möhürlənir.</summary>
    public async Task<LeaveOpenResult> ClaimReturnAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.step2.untrusted_clock", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        var request = await _repo.GetOpenForEmployeeForUpdateAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (request is null)
        {
            await _audit.WriteAsync("leave.step2.no_open", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.NotFound, null);
        }
        try
        {
            request.ClaimReturn(serverTime);
        }
        catch (InvalidOperationException)
        {
            // Status Outside deyilsə və ya vaxt sorğudan əvvəldirsə.
            await _audit.WriteAsync("leave.step2.invalid_state", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveOpenResult(LeaveVerificationOutcome.InvalidState, request);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step2.claimed", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new LeaveOpenResult(LeaveVerificationOutcome.Ok, request);
    }

    // ─────────────────────────── STEP 3A ─────────────────────────── //

    /// <summary>STEP 3A — [Təsdiqlə]. M-3: cərimə bazası
    /// <see cref="LeaveRequest.ResolvedReturnTime"/>-dən oxunur — operator klik anına GÖRƏ YOX.
    /// <para>
    /// <b>Batch D — Wave 11 D4 StoreScope integration:</b> <see cref="StoreScope"/> və
    /// icazə sətrinin bağlı olduğu <paramref name="leaveStoreId"/> qəbul edir. Camera Operator
    /// SingleStore-da fiziki kioskun mağazasından kənar qayıdışı verify edə bilməz; başqa
    /// mağazanı verify etməyə cəhd <see cref="StoreScopeViolationException"/> fail-closed atır.
    /// HR_Admin (AllStores) tenant içində hər mağazanı verify edə bilər. Method arg — defense-in-depth
    /// qatı: aqreqatın öz <c>StoreId</c>-si onsuz da yüklənəcək, amma UI-dan gələn dəyər ayrıca
    /// yoxlanır (mismatch → repo yüklənməmiş fail).
    /// </para></summary>
    public async Task<LeaveVerifyResult> VerifyReturnAsync(
        StoreScope actorStoreScope,
        Guid leaveStoreId,
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset? explicitActualReturnTime = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 11 D4 scope check — Camera Operator SingleStore, kioskun mağazasından
        // kənar leave verify edə bilməz. Fail-closed: repo/audit çağırılmır.
        actorStoreScope.Assert(leaveStoreId, "leave.step3.verify");

        return await VerifyReturnInternalAsync(tenantId, leaveRequestId, operatorId, explicitActualReturnTime, ct).ConfigureAwait(false);
    }

    // ─── Wave 11 D4 backwards-compat: köhnə imza leaveStoreId daşımır — birbaşa daxili
    // yola gedir (audit "root fallback"). Yeni UI çağırıları StoreScope overload-una köçürülməlidir.
    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — leave verify mağaza sərhədi assertion tələb olunur.")]
    public Task<LeaveVerifyResult> VerifyReturnAsync(
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset? explicitActualReturnTime = null,
        CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        return VerifyReturnInternalAsync(tenantId, leaveRequestId, operatorId, explicitActualReturnTime, ct);
    }

    private async Task<LeaveVerifyResult> VerifyReturnInternalAsync(
        Guid tenantId, Guid leaveRequestId, Guid operatorId,
        DateTimeOffset? explicitActualReturnTime,
        CancellationToken ct)
    {
        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("leave.step3.untrusted_clock", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.UntrustedClock, null);
        }

        var request = await _repo.GetByIdAsync(tenantId, leaveRequestId, ct).ConfigureAwait(false);
        if (request is null)
        {
            await _audit.WriteAsync("leave.step3.not_found", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.NotFound, null);
        }

        LeavePenalty penalty;
        try
        {
            penalty = request.VerifyReturn(operatorId, serverTime, explicitActualReturnTime);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("leave.step3.invalid_state", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
            return new LeaveVerifyResult(LeaveVerificationOutcome.InvalidState, null);
        }

        await _repo.SaveAsync(request, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            penalty.IsLate ? "leave.step3.verified_late" : "leave.step3.verified_ontime", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
        return new LeaveVerifyResult(LeaveVerificationOutcome.Ok, penalty);
    }
}

public enum LeaveVerificationOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    AlreadyOpen = 2,
    NotInStore = 3,
    NotFound = 4,
    InvalidState = 5,
}

public sealed record LeaveOpenResult(
    LeaveVerificationOutcome Outcome,
    KompasOS.Core.Domain.Leaves.LeaveRequest? Request);

public sealed record LeaveVerifyResult(LeaveVerificationOutcome Outcome, LeavePenalty? Penalty);
