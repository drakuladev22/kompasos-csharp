using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 4 — POS Səlahiyyət Siyasəti (Python <c>pos_threshold.py</c> köçürməsi).
/// <para>
/// <b>YALNIZ sənədləşdirmə/siyasət qeydi:</b> KompasOS-un öz kassa ekranı yoxdur. Bu use case
/// «bu işçiyə hansı endirim/ləğv/geri-qaytarma səlahiyyəti verilib?» sualının HR/audit
/// cavabını yazır və oxuyur — real POS əməliyyatını tutmur.
/// </para>
/// <para>
/// <b>ÜÇ QAT MÜHAFİZƏ (bax Python modul başlığı):</b>
/// (1) <see cref="Permission.CanManagePosThresholds"/> tələb olunur;
/// (2) <b>SELF-ESCALATION GUARD:</b> aktor öz-özünə hədd təyin edə bilməz;
/// (3) <b>STRICT HIERARCHY GUARD:</b> aktor yalnız CİDDİ ŞƏKİLDƏ aşağı pilləyə hədd təyin edə bilər
/// — bax <see cref="RoleGuard.CanActOn"/> (bərabərlik daxil deyil).
/// </para>
/// </summary>
public sealed class PosThresholdUseCase
{
    private readonly IPosThresholdRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IPosThresholdRoleLookup _roles;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public PosThresholdUseCase(
        IPosThresholdRepository repo, IPermissionService permissions,
        IPosThresholdRoleLookup roles, IServerClock clock, IAuditLog audit)
    {
        _repo = repo; _permissions = permissions; _roles = roles; _clock = clock; _audit = audit;
    }

    /// <summary>Cari sənəd — dialoqun ilkin doldurulması (sətir yoxdursa <c>null</c>).</summary>
    public async Task<PosPermissionThreshold?> GetThresholdAsync(
        Guid tenantId, Guid actorId, Guid subjectId, CancellationToken ct = default)
    {
        await RequireManageAsync(actorId, ct).ConfigureAwait(false);
        return await _repo.GetForEmployeeAsync(tenantId, subjectId, ct).ConfigureAwait(false);
    }

    /// <summary>Həddi təyin edir/yeniləyir. Audit MƏCBURİDİR.</summary>
    public async Task<PosPermissionThreshold> SetThresholdAsync(
        Guid tenantId, Guid actorId, Guid subjectId,
        decimal maxDiscountPct, bool canVoid, bool canRefund, string? note,
        decimal? ceilingPct = null, CancellationToken ct = default)
    {
        await RequireManageAsync(actorId, ct).ConfigureAwait(false);
        await RequireHierarchyAsync(actorId, subjectId, ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var existing = await _repo.GetForEmployeeAsync(tenantId, subjectId, ct).ConfigureAwait(false);
        var threshold = existing ?? new PosPermissionThreshold(
            thresholdId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: subjectId,
            maxDiscountPct: 0m,
            canVoid: false, canRefund: false,
            note: null, updatedBy: actorId,
            createdAt: now, updatedAt: now);

        // Yaradılma və yeniləmə EYNİ tavan yoxlamasından keçsin deyə həqiqi dəyərlər burada tətbiq olunur.
        threshold.SetThreshold(
            maxDiscountPct: maxDiscountPct,
            canVoid: canVoid, canRefund: canRefund,
            note: note, updatedBy: actorId, now: now,
            ceilingPct: ceilingPct ?? PosPermissionThreshold.DefaultDiscountCeiling);

        await _repo.SaveAsync(threshold, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"pos.threshold.set:{subjectId}:{maxDiscountPct}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return threshold;
    }

    /// <summary>Səlahiyyəti geri alır — soft delete (sətir SİLİNMİR).</summary>
    public async Task<PosPermissionThreshold> RevokeThresholdAsync(
        Guid tenantId, Guid actorId, Guid subjectId, CancellationToken ct = default)
    {
        await RequireManageAsync(actorId, ct).ConfigureAwait(false);
        await RequireHierarchyAsync(actorId, subjectId, ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var threshold = await _repo.GetForEmployeeAsync(tenantId, subjectId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Geri alınacaq POS həddi tapılmadı: {subjectId}");

        threshold.Revoke(deactivatedBy: actorId, now: now);
        await _repo.SaveAsync(threshold, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"pos.threshold.revoked:{subjectId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return threshold;
    }

    private async Task RequireManageAsync(Guid actorId, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(actorId, Permission.CanManagePosThresholds, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync("pos.threshold.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_manage_pos_thresholds» səlahiyyəti yoxdur.");
    }

    private async Task RequireHierarchyAsync(Guid actorId, Guid subjectId, CancellationToken ct)
    {
        // SELF-ESCALATION GUARD — aktor öz-özünə hədd təyin edə bilməz.
        if (actorId == subjectId)
        {
            await _audit.WriteAsync("pos.threshold.self_escalation_blocked", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException("Özünüzə POS səlahiyyəti təyin edə bilməzsiniz.");
        }

        // STRICT HIERARCHY GUARD — aktor yalnız CİDDİ ŞƏKİLDƏ aşağı pilləyə hədd təyin edə bilər.
        var actorRole = await _roles.GetRoleAsync(actorId, ct).ConfigureAwait(false);
        var subjectRole = await _roles.GetRoleAsync(subjectId, ct).ConfigureAwait(false);
        if (actorRole is null || subjectRole is null || !RoleGuard.CanActOn(actorRole.Value, subjectRole.Value))
        {
            await _audit.WriteAsync("pos.threshold.hierarchy_denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException(
                "STRICT HIERARCHY GUARD: yalnız ciddi şəkildə aşağı pilləyə POS həddi təyin edilə bilər.");
        }
    }
}

/// <summary>POS həddi aqreqatı üçün repository portu.
/// <remarks>
/// <b>Wave 8 B3:</b> köhnə <c>Guid tenantId</c> imzası [Obsolete] — TenantScope overload-una keç.
/// SaveAsync-ə <see cref="TenantScope"/> parametri əlavə edildi ki, çağıran scope aqreqatın
/// <see cref="PosPermissionThreshold.TenantId"/>-si ilə tutuşdurulsun (SEC-008).
/// </remarks>
/// </summary>
public interface IPosThresholdRepository
{
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<PosPermissionThreshold?> GetForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    Task<PosPermissionThreshold?> GetForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetForEmployeeAsync(tenantScope?.TenantId ?? Guid.Empty, employeeId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(PosPermissionThreshold threshold, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, PosPermissionThreshold threshold, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(threshold, ct);
#pragma warning restore CS0618
    }
}

/// <summary>İşçinin sistem rolunu qaytaran port. <see cref="RoleGuard"/> tətbiqi üçün.
/// <remarks>Wave 8 B3: TenantScope overload əlavə edildi — eyni employee_id müxtəlif
/// tenant-lərdə fərqli rol daşıya bilər (kadr köçürməsi, test data).</remarks>
/// </summary>
public interface IPosThresholdRoleLookup
{
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<SystemRole?> GetRoleAsync(Guid employeeId, CancellationToken ct = default);

    Task<SystemRole?> GetRoleAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetRoleAsync(employeeId, ct);
#pragma warning restore CS0618
    }
}
