using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 6, Faza 6.2 — «Şübhəli/Təyin olunmamış satış» növbəsinin manual həlli
/// (Python <c>sales_review_queue.py</c> köçürməsi).
/// <para>
/// <b>Qapı — <see cref="Permission.CanManageSalesPoints"/>:</b> ayrı flag YARADILMAYIB;
/// «xalları əl ilə düzəltmək, mükafat mübadiləsini təsdiqləmək» EYNİ məsuliyyət kateqoriyasıdır
/// (bax Python modul başlığı).
/// </para>
/// <para>
/// <b>Anti-fraud struktur zəmanəti:</b> <c>can_manage_sales_points</c> Store Manager-ə DEFOLT
/// verilmir (bax <see cref="PermissionCatalog"/>) — xal düzəlişi yalnız Root/CEO əməliyyatıdır.
/// </para>
/// </summary>
public sealed class SalesReviewQueueUseCase
{
    /// <summary>Səbəbin minimum uzunluğu — qısa səbəb sükutla təsdiq kimi işləməsin.</summary>
    public const int MinReasonLength = 5;
    /// <summary>Növbə səhifə fallback ölçüsü — həqiqi mənbə <c>system_limits.SALES_REVIEW_QUEUE_PAGE_SIZE</c>.</summary>
    public const int DefaultQueuePageSize = 50;

    private readonly ISalesReviewQueueRepository _repo;
    private readonly ISalesPointsAdjuster? _points;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public SalesReviewQueueUseCase(
        ISalesReviewQueueRepository repo,
        ISalesPointsAdjuster? points,
        IPermissionService permissions,
        IServerClock clock,
        IAuditLog audit)
    {
        _repo = repo; _points = points; _permissions = permissions; _clock = clock; _audit = audit;
    }

    public async Task<IReadOnlyList<SalesReviewItem>> QueueAsync(
        Guid tenantId, Guid actorId, Guid? serverId = null, int? limit = null,
        CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sales_queue.list", ct).ConfigureAwait(false);
        return await _repo.ListQueueAsync(scope, serverId, limit ?? DefaultQueuePageSize, ct).ConfigureAwait(false);
    }

    public async Task<int> QueueSizeAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sales_queue.size", ct).ConfigureAwait(false);
        return await _repo.QueueSizeAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary>Sətri BAŞQA işçiyə bağlayır və (mümkünsə) xalı köçürür.
    /// <para>
    /// <b>Batch D — Wave 12 D5 StoreScope integration:</b> UI-dan gələn <see cref="StoreScope"/>
    /// və <paramref name="saleStoreId"/> yoxlanır ki, Store Manager başqa mağazanın satış
    /// növbəsində yenidən-təyinat aparmasın. Defense-in-depth: <c>can_manage_sales_points</c>
    /// onsuz da yuxarıda tələb olunur, amma satış xalı bir mağazadan digərinə köçürmə üçün
    /// scope filter-i AYRICA lazımdır — anti-fraud paylanmasında bunu yalnız hardlock yox,
    /// scope da qadağan etməlidir.
    /// </para></summary>
    public async Task<QueueResolution> ReassignAsync(
        StoreScope actorStoreScope,
        Guid saleStoreId,
        Guid tenantId, Guid actorId, Guid transactionId,
        Guid newEmployeeId, string newEmployeeName, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(saleStoreId, "sales_queue.reassign");
        return await ReassignInternalAsync(tenantId, actorId, transactionId, newEmployeeId, newEmployeeName, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D5: StoreScope overload istifadə et — satış növbəsi mağaza sərhədi assertion tələb olunur.")]
    public Task<QueueResolution> ReassignAsync(
        Guid tenantId, Guid actorId, Guid transactionId,
        Guid newEmployeeId, string newEmployeeName, string reason,
        CancellationToken ct = default) =>
        ReassignInternalAsync(tenantId, actorId, transactionId, newEmployeeId, newEmployeeName, reason, ct);

    private async Task<QueueResolution> ReassignInternalAsync(
        Guid tenantId, Guid actorId, Guid transactionId,
        Guid newEmployeeId, string newEmployeeName, string reason,
        CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sales_queue.reassign", ct).ConfigureAwait(false);
        var cleaned = CleanReason(reason);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var item = await _repo.GetAsync(scope, transactionId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Satış sətri tapılmadı: {transactionId}");

        var updated = item.Reassign(newEmployeeId, newEmployeeName);
        await _repo.AssignAsync(scope, transactionId, newEmployeeId, item.StoreId, actorId, now, ct).ConfigureAwait(false);

        // Xal köçürməsi opsionaldır — modul Feature Toggle ilə söndürülə bilər.
        var transferred = false;
        if (_points is not null && item.StoreId is Guid store && item.SuggestedEmployeeId != newEmployeeId)
        {
            await _points.TransferForTransactionAsync(
                tenantId, transactionId, item.SuggestedEmployeeId, newEmployeeId,
                store, item.GrossAmount.Amount, actorId, cleaned, ct).ConfigureAwait(false);
            transferred = true;
        }

        await _audit.WriteAsync($"sales_match.reassigned:{transactionId}:{newEmployeeId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return new QueueResolution(updated, newEmployeeId, transferred);
    }

    /// <summary>Sistemin təxminini təsdiqləyir — xal toxunulmur, sətir növbədən çıxır.
    /// <para>Batch D Wave 12 D5: <see cref="StoreScope"/> assertion — reassign ilə eyni səbəb.</para>
    /// </summary>
    public async Task<QueueResolution> ConfirmAsync(
        StoreScope actorStoreScope,
        Guid saleStoreId,
        Guid tenantId, Guid actorId, Guid transactionId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(saleStoreId, "sales_queue.confirm");
        return await ConfirmInternalAsync(tenantId, actorId, transactionId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D5: StoreScope overload istifadə et — satış növbəsi mağaza sərhədi assertion tələb olunur.")]
    public Task<QueueResolution> ConfirmAsync(
        Guid tenantId, Guid actorId, Guid transactionId,
        CancellationToken ct = default) =>
        ConfirmInternalAsync(tenantId, actorId, transactionId, ct);

    private async Task<QueueResolution> ConfirmInternalAsync(
        Guid tenantId, Guid actorId, Guid transactionId,
        CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sales_queue.confirm", ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var item = await _repo.GetAsync(scope, transactionId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Satış sətri tapılmadı: {transactionId}");

        // Domain qadağa: SuggestedEmployeeId null olarsa istisna atır.
        var updated = item.ConfirmMatch();
        await _repo.ConfirmAsync(scope, transactionId, actorId, now, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"sales_match.confirmed:{transactionId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return new QueueResolution(updated, updated.SuggestedEmployeeId!.Value, PointsTransferred: false);
    }

    private static string CleanReason(string raw)
    {
        var cleaned = (raw ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new ArgumentException($"Səbəb minimum {MinReasonLength} simvol olmalıdır.", nameof(raw));
        return cleaned;
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManageSalesPoints, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_manage_sales_points» səlahiyyəti yoxdur.");
    }
}

/// <summary>Bir sətrin həlli — ekranın göstərdiyi nəticə.</summary>
public sealed record QueueResolution(SalesReviewItem Item, Guid AssignedTo, bool PointsTransferred);

/// <summary>1C sync növbəsi portu.
/// <remarks>Wave 10 B: köhnə imzalar [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface ISalesReviewQueueRepository
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<SalesReviewItem?> GetAsync(Guid transactionId, CancellationToken ct = default);
    Task<SalesReviewItem?> GetAsync(TenantScope tenantScope, Guid transactionId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(transactionId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<SalesReviewItem>> ListQueueAsync(Guid tenantId, Guid? serverId, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<SalesReviewItem>> ListQueueAsync(TenantScope tenantScope, Guid? serverId, int limit, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListQueueAsync(tenantScope?.TenantId ?? Guid.Empty, serverId, limit, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> QueueSizeAsync(Guid tenantId, CancellationToken ct = default);
    Task<int> QueueSizeAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return QueueSizeAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task AssignAsync(Guid transactionId, Guid employeeId, Guid? storeId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default);
    Task AssignAsync(TenantScope tenantScope, Guid transactionId, Guid employeeId, Guid? storeId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return AssignAsync(transactionId, employeeId, storeId, matchedBy, matchedAt, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task ConfirmAsync(Guid transactionId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default);
    Task ConfirmAsync(TenantScope tenantScope, Guid transactionId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ConfirmAsync(transactionId, matchedBy, matchedAt, ct);
#pragma warning restore CS0618
    }
}

/// <summary>Xal tərəfindəki düzəliş — <see cref="SalesPointsUseCase"/> bunu ödəyir.</summary>
public interface ISalesPointsAdjuster
{
    Task TransferForTransactionAsync(
        Guid tenantId, Guid transactionId,
        Guid? fromEmployeeId, Guid toEmployeeId,
        Guid storeId, decimal grossAmount,
        Guid actorId, string reason,
        CancellationToken ct = default);
}
