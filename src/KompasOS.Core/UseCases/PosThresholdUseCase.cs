using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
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
    private readonly ISystemLimits? _limits;

    /// <param name="limits">
    /// <c>POS_MAX_DISCOUNT_PCT_CEILING</c> mənbəyi. Opsionaldır (test/erkən-boot yolu),
    /// verilməsə sinif sabiti FALLBACK kimi işləyir.
    /// </param>
    public PosThresholdUseCase(
        IPosThresholdRepository repo, IPermissionService permissions,
        IPosThresholdRoleLookup roles, IServerClock clock, IAuditLog audit,
        ISystemLimits? limits = null)
    {
        _repo = repo; _permissions = permissions; _roles = roles; _clock = clock; _audit = audit;
        _limits = limits;
    }

    /// <summary>
    /// Endirim tavanını <c>system_limits</c>-dən oxuyur (#53).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> çağıranların HEÇ BİRİ <c>ceilingPct</c> ötürmürdü və fallback
    /// 100% idi — yəni «maksimum endirim tavanı» praktikada HƏMİŞƏ 100% olurdu. Root
    /// paneldə dəyər yazılırdı, satış nöqtəsində isə heç bir təsiri yox idi.
    /// </para>
    ///
    /// <para>
    /// <b>Oxuna bilməsə 100% QAYTARILMIR</b> — sinif sabiti işlədilir və o, məhz 100-dür;
    /// lakin səbəb budur: tavanı sükutla 0-a endirmək bütün endirimləri bloklayardı,
    /// yəni «limit oxunmadı» xətası satışı dayandırardı.
    /// </para>
    /// </summary>
    private async Task<decimal> ResolveCeilingAsync(TenantScope scope, CancellationToken ct)
    {
        if (_limits is null) return PosPermissionThreshold.DefaultDiscountCeiling;

        var raw = await _limits
            .GetDecimalAsync(scope, SystemLimitKey.PosMaxDiscountPctCeiling, ct)
            .ConfigureAwait(false);

        // 0 və mənfi dəyər konfiqurasiya səhvidir — fallback tətbiq olunur.
        return raw > 0 && raw <= 100 ? raw : PosPermissionThreshold.DefaultDiscountCeiling;
    }

    /// <summary>Cari sənəd — dialoqun ilkin doldurulması (sətir yoxdursa <c>null</c>).</summary>
    public async Task<PosPermissionThreshold?> GetThresholdAsync(
        Guid tenantId, Guid actorId, Guid subjectId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireManageAsync(scope, actorId, ct).ConfigureAwait(false);
        return await _repo.GetForEmployeeAsync(scope, subjectId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Bir neçə işçinin həddi — «POS hədləri» ekranının rol matrisi üçün.
    /// <para>
    /// <b>Niyə ayrıca (canlı QA, 2026-10-03):</b> ekran hər işçi üçün <see cref="GetThresholdAsync"/>
    /// çağırırdı — icazə + hədd = 2 sorğu × N işçi, uzaq pooler-lə ekran 15 s-də yüklənmirdi;
    /// icazəsiz aktorda isə hər işçi üçün ayrıca <c>pos.threshold.denied</c> audit sətri düşürdü.
    /// İcazə AKTOR üzrədir (işçidən asılı deyil), ona görə bir yoxlama eyni zəmanəti verir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, PosPermissionThreshold>> GetThresholdsAsync(
        Guid tenantId, Guid actorId, IReadOnlyCollection<Guid> subjectIds, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireManageAsync(scope, actorId, ct).ConfigureAwait(false);
        return await _repo.GetForEmployeesAsync(scope, subjectIds, ct).ConfigureAwait(false);
    }

    /// <summary>Həddi təyin edir/yeniləyir. Audit MƏCBURİDİR.
    /// <para>
    /// <b>Batch D — Wave 12 D5 StoreScope integration:</b> UI aktorun scope-unu və subject işçinin
    /// bağlı olduğu mağazanı (<paramref name="thresholdStoreId"/>) ötürür. Store Manager öz
    /// mağazasından kənar işçiyə POS həddi təyin edə bilməz — self-escalation/strict hierarchy
    /// guard-ının ÜÇÜNCÜ qatı: eyni pilləli başqa Store Manager-in işçisinə də toxunmamalıdır.
    /// </para></summary>
    public async Task<PosPermissionThreshold> SetThresholdAsync(
        StoreScope actorStoreScope,
        Guid thresholdStoreId,
        Guid tenantId, Guid actorId, Guid subjectId,
        decimal maxDiscountPct, bool canVoid, bool canRefund, string? note,
        decimal? ceilingPct = null, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(thresholdStoreId, "pos.threshold.set");
        return await SetThresholdInternalAsync(tenantId, actorId, subjectId, maxDiscountPct, canVoid, canRefund, note, ceilingPct, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D5: StoreScope overload istifadə et — POS həddi mağaza sərhədi assertion tələb olunur.")]
    public Task<PosPermissionThreshold> SetThresholdAsync(
        Guid tenantId, Guid actorId, Guid subjectId,
        decimal maxDiscountPct, bool canVoid, bool canRefund, string? note,
        decimal? ceilingPct = null, CancellationToken ct = default) =>
        SetThresholdInternalAsync(tenantId, actorId, subjectId, maxDiscountPct, canVoid, canRefund, note, ceilingPct, ct);

    private async Task<PosPermissionThreshold> SetThresholdInternalAsync(
        Guid tenantId, Guid actorId, Guid subjectId,
        decimal maxDiscountPct, bool canVoid, bool canRefund, string? note,
        decimal? ceilingPct, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireManageAsync(scope, actorId, ct).ConfigureAwait(false);
        await RequireHierarchyAsync(scope, actorId, subjectId, ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var existing = await _repo.GetForEmployeeAsync(scope, subjectId, ct).ConfigureAwait(false);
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
            // #53 — tavan artıq Root parametrindən gəlir; çağıranlar onu ötürmürdü və
            // fallback 100% olduğu üçün siyasət heç vaxt tətbiq edilmirdi.
            ceilingPct: ceilingPct ?? await ResolveCeilingAsync(scope, ct).ConfigureAwait(false));

        await _repo.SaveAsync(scope, threshold, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"pos.threshold.set:{subjectId}:{maxDiscountPct}", actorId, scope, ct).ConfigureAwait(false);
        return threshold;
    }

    /// <summary>Səlahiyyəti geri alır — soft delete (sətir SİLİNMİR).
    /// <para>Batch D Wave 12 D5: <see cref="StoreScope"/> assertion — set ilə eyni səbəb.</para>
    /// </summary>
    public async Task<PosPermissionThreshold> RevokeThresholdAsync(
        StoreScope actorStoreScope,
        Guid thresholdStoreId,
        Guid tenantId, Guid actorId, Guid subjectId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(thresholdStoreId, "pos.threshold.revoke");
        return await RevokeThresholdInternalAsync(tenantId, actorId, subjectId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D5: StoreScope overload istifadə et — POS həddi mağaza sərhədi assertion tələb olunur.")]
    public Task<PosPermissionThreshold> RevokeThresholdAsync(
        Guid tenantId, Guid actorId, Guid subjectId, CancellationToken ct = default) =>
        RevokeThresholdInternalAsync(tenantId, actorId, subjectId, ct);

    private async Task<PosPermissionThreshold> RevokeThresholdInternalAsync(
        Guid tenantId, Guid actorId, Guid subjectId, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireManageAsync(scope, actorId, ct).ConfigureAwait(false);
        await RequireHierarchyAsync(scope, actorId, subjectId, ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var threshold = await _repo.GetForEmployeeAsync(scope, subjectId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Geri alınacaq POS həddi tapılmadı: {subjectId}");

        threshold.Revoke(deactivatedBy: actorId, now: now);
        await _repo.SaveAsync(scope, threshold, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"pos.threshold.revoked:{subjectId}", actorId, scope, ct).ConfigureAwait(false);
        return threshold;
    }

    private async Task RequireManageAsync(TenantScope scope, Guid actorId, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManagePosThresholds, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync("pos.threshold.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_manage_pos_thresholds» səlahiyyəti yoxdur.");
    }

    private async Task RequireHierarchyAsync(TenantScope scope, Guid actorId, Guid subjectId, CancellationToken ct)
    {
        // SELF-ESCALATION GUARD — aktor öz-özünə hədd təyin edə bilməz.
        if (actorId == subjectId)
        {
            await _audit.WriteAsync("pos.threshold.self_escalation_blocked", actorId, scope, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException("Özünüzə POS səlahiyyəti təyin edə bilməzsiniz.");
        }

        // STRICT HIERARCHY GUARD — aktor yalnız CİDDİ ŞƏKİLDƏ aşağı pilləyə hədd təyin edə bilər.
        var actorRole = await _roles.GetRoleAsync(scope, actorId, ct).ConfigureAwait(false);
        var subjectRole = await _roles.GetRoleAsync(scope, subjectId, ct).ConfigureAwait(false);
        if (actorRole is null || subjectRole is null || !RoleGuard.CanActOn(actorRole.Value, subjectRole.Value))
        {
            await _audit.WriteAsync("pos.threshold.hierarchy_denied", actorId, scope, ct).ConfigureAwait(false);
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

    /// <summary>
    /// Bir neçə işçinin həddi BİR oxu ilə; həddi olmayan işçi lüğətə düşmür. Default impl
    /// tək-işçi yoluna düşür ki, test adapter-ləri override etməyə məcbur olmasın; Postgres
    /// adapter-i tək sorğu ilə override edir (canlı QA 2026-10-03 — ekran N ardıcıl sorğu edirdi).
    /// </summary>
    async Task<IReadOnlyDictionary<Guid, PosPermissionThreshold>> GetForEmployeesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, PosPermissionThreshold>();
        foreach (var id in employeeIds)
            if (await GetForEmployeeAsync(tenantScope, id, ct).ConfigureAwait(false) is { } t)
                result[id] = t;
        return result;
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
