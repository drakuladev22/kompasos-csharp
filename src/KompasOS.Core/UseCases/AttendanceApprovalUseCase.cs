using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 STEP C — kamera operatoru attendance-ı təsdiq/rədd edir.
/// `can_verify_returns` və digər kamera-only flag-lər əvvəl <see cref="PermissionGuard"/>-da
/// yoxlanılıb; burada yalnız operatorun uyğun rolu daşıdığı təsdiq edilir.
/// Rədd üçün səbəb ≥10 simvol olmalıdır (SPEC tələbi).
/// <para>
/// <b>Batch D — Wave 8 pattern nümunəsi:</b> UI-dan gələn <see cref="StoreScope"/> və
/// <c>recordStoreId</c> yoxlanılır ki, Store Manager başqa mağazanın attendance-ini təsdiq
/// edə bilməsin. Kamera operatoru rolu STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/>
/// daşıyır — kioskun bağlı olduğu tək mağazadan kənar record-a onsuz da toxuna bilməz.
/// HR_Admin isə <see cref="StoreScope.AllStores"/> ilə həmişə keçir. Bu UC 21 UC-nin PATTERN
/// nümunəsidir; digərləri Batch D mini-wave-lərində sıralanacaq.
/// </para>
/// <para>
/// <b>Niyə <c>recordStoreId</c> method parametri (constructor-injected accessor deyil):</b>
/// bu UC-ni çağıran ViewModel <c>attendance_records</c> siyahısını gördüyünə görə hər sətrin
/// <c>store_id</c>-sini onsuz da əlində saxlayır (repository sxema-adaptive query-si
/// gətirir). Method arg defense-in-depth qatıdır — HƏTTA UI səhvən yanlış storeId ötürsə,
/// Batch D mini-wave-də adapter səviyyəli <c>WHERE store_id IN (@scope)</c> filter-i eyni
/// sətri onsuz da qaytarmayacaq. İki qat lazımdır: UC assertion audit yazır, repo filter
/// heç bir sətir qaytarmır (fail-closed).
/// </para>
/// </summary>
public sealed class AttendanceApprovalUseCase
{
    private const int MinRejectReasonLength = 10;

    private readonly IAttendanceStore _attendance;
    private readonly IAuditLog _audit;

    public AttendanceApprovalUseCase(IAttendanceStore attendance, IAuditLog audit)
    {
        _attendance = attendance;
        _audit = audit;
    }

    public async Task<bool> ApproveAsync(
        StoreScope actorStoreScope,
        Guid recordStoreId,
        Guid attendanceId,
        Guid operatorId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null)
            throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D scope check — StoreScopeViolationException fail-closed atır; audit
        // pipeline `IsSecurityCritical=true` görüb ayrıca alarm channel-ə yönləndirir.
        actorStoreScope.Assert(recordStoreId, "attendance.approve");

        var ok = await _attendance.VerifyAsync(attendanceId, operatorId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "checkin.step_c.approved" : "checkin.step_c.approve_failed", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }

    public async Task<ApproveResult> RejectAsync(
        StoreScope actorStoreScope,
        Guid recordStoreId,
        Guid attendanceId,
        Guid operatorId,
        string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null)
            throw new ArgumentNullException(nameof(actorStoreScope));

        actorStoreScope.Assert(recordStoreId, "attendance.reject");

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < MinRejectReasonLength)
            return ApproveResult.Rejected("Səbəb ən azı 10 simvol olmalıdır.");
        var ok = await _attendance.RejectAsync(attendanceId, operatorId, reason.Trim(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "checkin.step_c.rejected" : "checkin.step_c.reject_failed", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok ? ApproveResult.Ok : ApproveResult.Rejected("Baza əməliyyatı uğursuz oldu.");
    }
}

public sealed record ApproveResult(bool IsOk, string? ErrorMessage)
{
    public static readonly ApproveResult Ok = new(true, null);
    public static ApproveResult Rejected(string msg) => new(false, msg);
}
