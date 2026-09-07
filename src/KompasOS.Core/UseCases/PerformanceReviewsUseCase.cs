using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Performance;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 8 #20 — Performans qiymətləndirməsi use-case. Python <c>performance_reviews.py</c>
/// köçürməsi. Mövcud <see cref="PerformanceReview"/> aqreqatı ilə işləyir.
/// <para>
/// <b>ÖZ-ÖZÜNÜ QİYMƏTLƏNDİRMƏ ÜÇ QATDA</b> tutulur:
/// (1) Use-case erkən yoxlama (DB-yə yararsız sorğu getmir),
/// (2) Domen aqreqatı (<see cref="SelfReviewNotAllowedException"/>),
/// (3) DB CHECK (skript-lə ekranı yan keçən üçün).
/// </para>
/// <para>
/// <b>STRICT HIERARCHY GUARD:</b> Reviewer YALNIZ hiyerarxiyaca strict AŞAĞI işçini qiymətləndirə
/// bilər — <see cref="Employee.Outranks"/> birbaşa çağırılır. ROOT üçün istisna YOXDUR
/// (bu, funksional icazə deyil, struktur qaydadır).
/// </para>
/// <para>
/// <b>TƏKRAR QİYMƏTLƏNDİRMƏ MÖVCUDU YENİLƏYİR:</b> `UNIQUE(tenant,employee,period)`. Sükutla
/// rədd yerinə düzəliş qəbul edilir — audit before/after itki qoymur.
/// </para>
/// </summary>
public sealed class PerformanceReviewsUseCase
{
    private readonly IPerformanceReviewRepository _reviews;
    private readonly IEmployeeRepository _employees;
    private readonly IKpiCatalogProvider _catalogProvider;
    private readonly IPerformanceReviewNotifier _notifier;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly IDomainEventDispatcher _events;

    public PerformanceReviewsUseCase(
        IPerformanceReviewRepository reviews,
        IEmployeeRepository employees,
        IKpiCatalogProvider catalogProvider,
        IPerformanceReviewNotifier notifier,
        IServerClock clock,
        IAuditLog audit,
        IDomainEventDispatcher events,
        IPermissionService permissions)
    {
        _reviews = reviews;
        _employees = employees;
        _catalogProvider = catalogProvider;
        _notifier = notifier;
        _clock = clock;
        _audit = audit;
        _events = events;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>
    /// #61 — <c>can_conduct_performance_review</c> qapısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> yeganə qapı Strict Hierarchy Guard idi (aktor hədəfdən yuxarı
    /// olmalıdır). O, STRUKTUR zəmanətdir və qalır — lakin «kim ümumiyyətlə qiymətləndirmə
    /// apara bilər» sualı AYRI qərardır: hər menecerin performans dəyərləndirməsi yazmağı
    /// gözlənilmir. Flag kataloqda vardı, kod ona heç vaxt baxmırdı.
    /// </para>
    ///
    /// <para>
    /// <b>İki qat birlikdə işləyir:</b> flag «icazən varmı», iyerarxiya «kimə» sualına cavab
    /// verir. Yalnız biri qalsaydı, ya hər kəs qiymətləndirərdi, ya da flag mənasız olardı.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    public async Task<PerformanceReview> SubmitReviewAsync(
        Guid tenantId, Guid actorId, Guid employeeId, string period,
        IReadOnlyDictionary<string, int> ratings, string? notes,
        CancellationToken ct = default)
    {
        // (0) İcazə qapısı — iyerarxiyadan ƏVVƏL: icazəsi olmayan aktor «kimə» sualına
        // ümumiyyətlə çatmamalıdır (fail-closed).
        var permissionScope = TenantScope.Create(tenantId);
        if (!await _permissions
            .HasPermissionAsync(permissionScope, actorId, Permission.CanConductPerformanceReview, ct)
            .ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException(
                "Performans qiymətləndirməsi üçün `can_conduct_performance_review` icazəsi tələb olunur.");
        }

        // (1) Erkən öz-özünə qiymət yoxlaması — DB-yə çatmadan aydın mesaj.
        if (actorId == employeeId)
            throw new SelfReviewNotAllowedException(
                "Vəzifə ayrılığı: qiymətləndirən özünü qiymətləndirə bilməz.");

        var actor = await _employees.GetByIdAsync(tenantId, actorId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Aktor tapılmadı.");
        var subject = await _employees.GetByIdAsync(tenantId, employeeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Qiymətləndiriləcək işçi tapılmadı.");

        // Strict Hierarchy Guard — Employee.Outranks birbaşa çağırılır (modul başlığı).
        if (!actor.Outranks(subject))
            throw new UnauthorizedAccessException(
                "STRICT HIERARCHY GUARD: yalnız CİDDİ ŞƏKİLDƏ aşağı pilləni qiymətləndirmək olar.");

        // Root-un CARİ KPI kataloquna görə süz — köhnə kod sükutla ATILIR (Root kataloqu
        // forma açıldıqdan sonra dəyişə bilər, tam rədd etmək daha zərərlidir).
        var catalog = await _catalogProvider.GetKpiCatalogAsync(tenantId, ct).ConfigureAwait(false);
        var codes = new HashSet<string>(catalog.Select(k => k.Code), StringComparer.OrdinalIgnoreCase);
        var filtered = ratings
            .Where(r => codes.Contains(r.Key.Trim()))
            .ToDictionary(r => r.Key.Trim().ToUpperInvariant(), r => r.Value, StringComparer.Ordinal);
        if (filtered.Count == 0)
            throw new InvalidOperationException("Heç bir tanınan KPI göndərilməyib.");

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — qiymətləndirmə yazıla bilməz.");

        var scope = TenantScope.Create(tenantId);
        var existing = await _reviews.GetAsync(scope, employeeId, period, ct).ConfigureAwait(false);
        PerformanceReview review;
        string action;
        if (existing is not null)
        {
            existing.UpdateRatings(actorId, filtered, notes, now);
            review = existing;
            action = "performance_review.updated";
        }
        else
        {
            review = new PerformanceReview(
                Guid.NewGuid(), tenantId, employeeId, actorId,
                period, filtered, notes, now, now);
            action = "performance_review.submitted";
        }

        await _reviews.SaveAsync(scope, review, ct).ConfigureAwait(false);
        // Audit istisna udmur (CLAUDE.md §5).
        await _audit.WriteAsync($"{action}:{review.Id}:{employeeId}:{period}", actorId, scope, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(review.CollectEvents(), ct).ConfigureAwait(false);

        // ŞƏXSİ bildiriş — TENANT_NOTIFICATION_AUDIENCE süzgəcindən asılı deyil.
        await _notifier.NotifyReviewRecordedAsync(
            tenantId, employeeId, period, ct).ConfigureAwait(false);

        return review;
    }

    /// <summary>
    /// Profil ekranının "Performans Tarixçəm" bölməsi — <b>flag TƏLƏB OLUNMUR</b>: bu, işçinin
    /// öz tarixçəsidir.
    /// </summary>
    public Task<IReadOnlyList<PerformanceReview>> ListOwnAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
        => _reviews.ListForEmployeeAsync(TenantScope.Create(tenantId), employeeId, ct);

    /// <summary>Composer ekranının keçmiş dövrlər siyahısı — hiyerarxiya yoxlanır.</summary>
    public async Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(
        Guid tenantId, Guid actorId, Guid employeeId, CancellationToken ct = default)
    {
        if (actorId != employeeId)
        {
            var actor = await _employees.GetByIdAsync(tenantId, actorId, ct).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Aktor tapılmadı.");
            var subject = await _employees.GetByIdAsync(tenantId, employeeId, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("İşçi tapılmadı.");
            if (!actor.Outranks(subject))
                throw new UnauthorizedAccessException(
                    "STRICT HIERARCHY GUARD: yalnız aşağı pillənin tarixçəsinə baxıla bilər.");
        }
        return await _reviews.ListForEmployeeAsync(TenantScope.Create(tenantId), employeeId, ct).ConfigureAwait(false);
    }
}

public interface IPerformanceReviewRepository
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<PerformanceReview?> GetAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(PerformanceReview review, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu oxu — bağlantıda <c>app.tenant_id</c> qurulur, WHERE-də NULL-OR-match.</summary>
    Task<PerformanceReview?> GetAsync(TenantScope tenantScope, Guid employeeId, string period, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return GetAsync(tid, employeeId, period, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu yazma — <c>AssertTenantMatch</c> ilə cross-tenant fail-closed.</summary>
    Task SaveAsync(TenantScope tenantScope, PerformanceReview review, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(review, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu list — bağlantıda RLS + WHERE NULL-OR-match.</summary>
    Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListForEmployeeAsync(tid, employeeId, ct);
#pragma warning restore CS0618
    }
}

/// <summary>KPI kataloqunun bir sətri — Root <c>PERFORMANCE_REVIEW_KPI_CATALOG</c>-dan gəlir.</summary>
public sealed record KpiDefinition(string Code, string LabelAz);

/// <summary>ROOT parametrindən KPI siyahısını verən port (yararsız hissələr sükutla ATILIR).</summary>
public interface IKpiCatalogProvider
{
    Task<IReadOnlyList<KpiDefinition>> GetKpiCatalogAsync(Guid tenantId, CancellationToken ct = default);
}

public interface IPerformanceReviewNotifier
{
    Task NotifyReviewRecordedAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default);
}
