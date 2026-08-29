using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4/6 — Aylıq İcmalda cərimə qərarı (Python <c>fine_review_use_case.py</c>
/// ekvivalenti). <see cref="FineIssuanceUseCase"/>-dən FƏRQLİ: bu, YENİ cərimə yaratmır,
/// artıq <see cref="FineStatus.PendingReview"/> statusunda olan cərimə üzərində QƏRAR verir.
/// <para>
/// <b>can_publish_fines HƏR İKİ metodda tələb olunur:</b> Rədd (<see cref="RejectAsync"/>)
/// də İCMAL SƏLAHİYYƏTİDİR (<see cref="Fine.DiscardInReview"/>) — "Sil" düyməsini görən
/// hər kəs onu Root/CEO/Admin/HR_Admin-dən başqası ola bilməz, çünki bu, CLAUDE.md §5-in
/// kamera-only anti-fraud siyahısındakı flag-dir (StoreManager/Seller-ə HEÇ VAXT verilmir).
/// </para>
/// <para>
/// <b>Batch D — Wave 9 StoreScope integration:</b> hər iki metod <see cref="StoreScope"/>
/// qəbul edir. Cərimə yükləndikdən sonra <c>fine.StoreId</c> aktorun scope-una qarşı yoxlanılır.
/// <b>Niyə defense-in-depth:</b> Store Manager onsuz da <c>can_publish_fines</c> daşımır
/// (CameraOnly), amma StoreScope assertion-u tenant içində cross-store review sızmasının qarşısını
/// alır — məs. HR_Admin çoxlu mağazaya sahibdir, amma UI-də başqa mağazanın fine-ı səhvən açılsa
/// fail-closed atır.
/// </para>
/// </summary>
public sealed class FineReviewUseCase
{
    private readonly IFineRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public FineReviewUseCase(
        IFineRepository repo,
        IPermissionService permissions,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog audit)
    {
        _repo = repo;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>«Bütün Filiallara Göndər» — icmalda təsdiq. Etiraz pəncərəsi bu andan başlayır.
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə mağaza-səviyyəli defense-in-depth.</para></summary>
    public async Task<Fine> ApproveAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid fineId, Guid? reviewBatchId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePermissionAsync(scope, actorId, "approve", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(actorId, "approve", ct).ConfigureAwait(false);
        var fine = await LoadInTenantAsync(scope, tenantId, fineId, ct).ConfigureAwait(false);

        // Wave 9 scope check — fine YÜKLƏNDİKDƏN sonra, çünki store_id yalnız aggregate-dədir.
        // Fail-closed: uyğunsuzluqda mutation baş vermir, audit-də "denied" görünmür (violation
        // exception onsuz da IsSecurityCritical alarm channel-ə düşür — StoreScope.Assert şərhinə bax).
        actorStoreScope.Assert(fine.StoreId, "fine.review.approve");

        fine.Publish(actorId, now, reviewBatchId: reviewBatchId);

        await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.review.approved:{fine.Id}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>İcmalda «Sil» — cərimə heç vaxt işçiyə görünmür (bax <see cref="Fine.DiscardInReview"/>).
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə mağaza-səviyyəli defense-in-depth.</para></summary>
    public async Task<Fine> RejectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid fineId, string reason, Guid? reviewBatchId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePermissionAsync(scope, actorId, "reject", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(actorId, "reject", ct).ConfigureAwait(false);
        var fine = await LoadInTenantAsync(scope, tenantId, fineId, ct).ConfigureAwait(false);

        actorStoreScope.Assert(fine.StoreId, "fine.review.reject");

        fine.DiscardInReview(actorId, now, reason, reviewBatchId);

        await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.review.rejected:{fine.Id}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return fine;
    }

    // ─── Wave 9 backwards-compat overload-ları — köhnə çağırış AllStores(Root) ilə keçir.
    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> ApproveAsync(
        Guid tenantId, Guid actorId, Guid fineId, Guid? reviewBatchId = null,
        CancellationToken ct = default) =>
        ApproveAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, fineId, reviewBatchId, ct);

    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> RejectAsync(
        Guid tenantId, Guid actorId, Guid fineId, string reason, Guid? reviewBatchId = null,
        CancellationToken ct = default) =>
        RejectAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, fineId, reason, reviewBatchId, ct);

    private async Task RequirePermissionAsync(TenantScope scope, Guid actorId, string action, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanPublishFines, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"fine.review.{action}.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_publish_fines» icazəsi yoxdur.");
    }

    private async Task<DateTimeOffset> RequireTrustedNowAsync(Guid actorId, string action, CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"fine.review.{action}.untrusted_clock", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — icmal qərarı dayandırıldı.");
        }
        return now;
    }

    /// <summary><see cref="IFineRepository.GetByIdAsync"/> tenant süzgəci APARMIR (RLS-ə tabe
    /// deyil, interfeys şərhi) — çarpaz-tenant sızmanın qarşısı BURADA alınır.</summary>
    private async Task<Fine> LoadInTenantAsync(TenantScope scope, Guid tenantId, Guid fineId, CancellationToken ct)
    {
        var fine = await _repo.GetByIdAsync(scope, fineId, ct).ConfigureAwait(false);
        if (fine is null || fine.TenantId != tenantId)
            throw new InvalidOperationException($"Cərimə tapılmadı: {fineId}");
        return fine;
    }
}
