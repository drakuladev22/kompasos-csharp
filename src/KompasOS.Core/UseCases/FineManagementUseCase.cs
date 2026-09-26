using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4/6 — Aylıq İcmalın YÜKSƏK-səviyyəli əməliyyatları (Python <c>fine_management.py</c>
/// icmal hissəsinin köçürməsi).
/// <para>
/// <b>Bu use case YENİ cərimə YARATMIR</b> — <see cref="FineIssuanceUseCase"/> tək cərimə,
/// <see cref="FineReviewUseCase"/> tək qərar üçündür. Burada isə:
/// (1) <see cref="PublishBatchAsync"/> — bir mağazanın bütün PENDING_REVIEW cərimələrini
///     TOPLU nəşr edir («Bütün Filiallara Göndər»);
/// (2) <see cref="DiscardBatchAsync"/> — icmalda toplu «Sil»;
/// (3) <see cref="ReverseAsync"/> — nəşr olunmuş cəriməni ETİRAZDAN KƏNAR yollarla
///     (idarə qərarı, HR düzəlişi) ləğv/azaldır.
/// </para>
/// <para>
/// <b>SEC-8 audit tapıntısı — bütün əməliyyatlar EYNİ <c>reviewBatchId</c> ilə auditə düşür:</b>
/// hansı toplu icmalda qərar verildiyi sonradan sorulanda cavab verilə bilməlidir.
/// </para>
/// <para>
/// <b>VƏZİFƏ AYRILIĞI:</b> <see cref="ReverseAsync"/> cəriməni YAZAN operatoru bloklayır —
/// eyni şəxsin öz cəriməsini «REVERSED»-ə çevirməsi anti-fraud çuxurudur (Python
/// <c>fine_management._assert_not_issuer</c> qaydası).
/// </para>
/// <para>
/// <b>Batch D — Wave 9 StoreScope integration:</b> <see cref="PublishBatchAsync"/> mağaza
/// scope-una qarşı yoxlanır (batch-in özü bir <c>storeId</c>-yə bağlıdır); <see cref="DiscardBatchAsync"/>
/// hər cərimə üçün AYRICA per-fine yoxlama edir (fine ID-lər müxtəlif mağazalardan gələ bilər —
/// batch əməliyyat ID-si bunu birləşdirmir); <see cref="ReverseAsync"/> fine yükləndikdən sonra
/// yoxlanır. Fail-fast: bir cərimənin scope-un xaricində olması <see cref="StoreScopeViolationException"/>
/// atır və toplu əməliyyatın qismən icrasını dayandırır — qismən idxal ən pis vəziyyətdir
/// (fine.published_at bir hissəsində yazılsa, etiraz pəncərəsi paralel açılardı).
/// </para>
/// </summary>
public sealed class FineManagementUseCase
{
    private readonly IFineRepository _repo;
    private readonly IFineBatchQueries _queries;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// <c>FINE_APPEAL_WINDOW_HOURS</c> mənbəyi. <b>MƏCBURİDİR</b> — opsional olsaydı,
    /// limit qoşulmayan qurulma işçinin etiraz hüququnu sükutla 72 saata sabitləyərdi
    /// (bax <see cref="ResolveAppealWindowHoursAsync"/>).
    /// </summary>
    private readonly Domain.Policies.ISystemLimits _limits;

    public FineManagementUseCase(
        IFineRepository repo, IFineBatchQueries queries,
        IPermissionService permissions, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        Domain.Policies.ISystemLimits limits)
    {
        _repo = repo; _queries = queries; _permissions = permissions;
        _clock = clock; _events = events; _audit = audit;
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    /// <summary>
    /// Tenant-ın etiraz pəncərəsi (saat). Qüsurlu (≤0) dəyər SPEC defoltuna düşür: sıfır
    /// pəncərə işçinin etiraz hüququnu tamamilə silərdi.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>PublishBatchAsync</c> limiti HEÇ VAXT oxumurdu — ekran
    /// (<c>FineManagementViewModel</c>) parametri ötürmür, <c>Fine.Publish</c> isə
    /// <c>null</c> gələndə obyektin öz dəyərini saxlayır, o dəyər isə
    /// <c>Fine.Reconstitute</c>-dan gələn sabit 72-dir. Nəticədə
    /// <c>FINE_APPEAL_WINDOW_HOURS = 120</c> təyin etmiş tenant-ın işçisi 48 saatını
    /// itirirdi və heç bir xəbərdarlıq yox idi. Eyni normallaşdırma
    /// <see cref="FineReviewUseCase"/>-də artıq var idi — bu, ikinci ucdur.
    /// </para>
    /// </summary>
    private async Task<int> ResolveAppealWindowHoursAsync(TenantScope scope, CancellationToken ct)
    {
        var hours = await _limits
            .GetIntAsync(scope, Domain.Policies.SystemLimitKey.FineAppealWindowHours, ct)
            .ConfigureAwait(false);
        return hours > 0 ? hours : Fine.DefaultAppealWindowHours;
    }

    /// <summary>«Bütün Filiallara Göndər» — bir mağazanın gözləyən icmalını toplu nəşr edir.
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə <paramref name="storeId"/> yoxlanır.</para></summary>
    public async Task<BatchResult> PublishBatchAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid storeId,
        int? appealWindowHours = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch scope check — batch onsuz da tək mağaza ilə şablonlanıb (storeId parametri).
        // CameraOnly flag defense-in-depth; can_publish_fines Store Manager-də yoxdur, amma
        // HR_Admin-ə çoxlu mağaza icazəsi verilirsə, StoreScope bütün mağazaları keçir (AllStores).
        actorStoreScope.Assert(storeId, "fine.publish_batch");

        var scope = TenantScope.Create(tenantId);
        await RequirePublishAsync(scope, actorId, "fine.publish_batch", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "fine.publish_batch", ct).ConfigureAwait(false);
        var batchId = Guid.NewGuid();

        // Limit döngədən ƏVVƏL BİR DƏFƏ oxunur: eyni batch-in cərimələri fərqli pəncərə
        // almamalıdır (Root parametri nəşr ortasında dəyişsə də).
        var resolvedWindow = appealWindowHours is int explicitHours && explicitHours > 0
            ? explicitHours
            : await ResolveAppealWindowHoursAsync(scope, ct).ConfigureAwait(false);

        var pending = await _repo.ListPendingReviewAsync(scope, storeId, ct).ConfigureAwait(false);
        var applied = new List<Guid>();
        foreach (var fine in pending)
        {
            if (fine.TenantId != tenantId) continue;
            fine.Publish(actorId, now, resolvedWindow, batchId);
            await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
            applied.Add(fine.Id);
        }
        await _audit.WriteAsync($"fine.batch.published:{batchId}:{applied.Count}", actorId, scope, ct).ConfigureAwait(false);
        return new BatchResult(batchId, applied);
    }

    /// <summary>
    /// «Bütün Filiallara Göndər» — aktorun GÖRDÜYÜ bütün filialların gözləyən icmalını
    /// BİR batch ilə nəşr edir.
    ///
    /// <para>
    /// <b>Niyə tək-filial variantından ayrıca metod:</b> düymənin adı «bütün filiallara»dır,
    /// ekranda isə filial seçimi heç vaxt olmayıb — tək-filial yolu <c>Guid.Empty</c> ilə
    /// çağırılırdı və HEÇ NƏ nəşr etmirdi (canlı QA, 2026-09-26). Bir batch: icmal bir
    /// qərardır və «hansı toplu qərarda bağlandı?» sualının cavabı bir ID olmalıdır (SEC-8).
    /// </para>
    ///
    /// <para>
    /// Hər cərimənin filialı AYRICA yoxlanılır (<see cref="StoreScope.Assert(Guid, string)"/>):
    /// sorğu artıq scope ilə süzülüb, lakin repozitoriya adapteri səhv etsə başqa filialın
    /// cəriməsi sükutla nəşr olunmamalıdır — fail-fast.
    /// </para>
    /// </summary>
    public async Task<BatchResult> PublishAllInScopeAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId,
        int? appealWindowHours = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePublishAsync(scope, actorId, "fine.publish_all", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "fine.publish_all", ct).ConfigureAwait(false);
        var batchId = Guid.NewGuid();

        var resolvedWindow = appealWindowHours is int explicitHours && explicitHours > 0
            ? explicitHours
            : await ResolveAppealWindowHoursAsync(scope, ct).ConfigureAwait(false);

        var pending = await _repo.ListPendingReviewInScopeAsync(actorStoreScope, ct).ConfigureAwait(false);
        foreach (var fine in pending)
            if (fine.TenantId == tenantId) actorStoreScope.Assert(fine.StoreId, "fine.publish_all");

        var applied = new List<Guid>();
        foreach (var fine in pending)
        {
            if (fine.TenantId != tenantId) continue;
            fine.Publish(actorId, now, resolvedWindow, batchId);
            await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
            applied.Add(fine.Id);
        }
        await _audit.WriteAsync($"fine.batch.published:{batchId}:{applied.Count}", actorId, scope, ct).ConfigureAwait(false);
        return new BatchResult(batchId, applied);
    }

    /// <summary>İcmalda toplu «Sil» — cərimə heç vaxt işçiyə görünmür.
    /// <para>Batch D Wave 9: hər cərimə üçün AYRICA per-fine <see cref="StoreScope"/> yoxlaması —
    /// batch fərqli mağazalardan ID daşıya bilər, hər birini fine.StoreId ilə tutuşdururuq.</para></summary>
    public async Task<BatchResult> DiscardBatchAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, IReadOnlyCollection<Guid> fineIds, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePublishAsync(scope, actorId, "fine.discard_batch", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "fine.discard_batch", ct).ConfigureAwait(false);
        var batchId = Guid.NewGuid();

        var applied = new List<Guid>();
        foreach (var id in fineIds)
        {
            var fine = await _repo.GetByIdAsync(scope, id, ct).ConfigureAwait(false);
            if (fine is null || fine.TenantId != tenantId) continue;

            // Fail-fast: bir fine scope-un xaricindədirsə toplu əməliyyat dayanır (throw).
            // Qismən idxal etməyə üstünlük verə bilməzdik — DiscardInReview həm audit, həm event yayır,
            // yarım-batch işçi görünmüş cəriməni "silinmiş" göstərərdi.
            actorStoreScope.Assert(fine.StoreId, "fine.discard_batch");

            fine.DiscardInReview(actorId, now, reason, batchId);
            await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
            applied.Add(id);
        }
        await _audit.WriteAsync($"fine.batch.discarded:{batchId}:{applied.Count}", actorId, scope, ct).ConfigureAwait(false);
        return new BatchResult(batchId, applied);
    }

    /// <summary>
    /// Nəşr olunmuş cəriməni etirazdan KƏNAR yollarla ləğv/azaldır (idarə qərarı, HR düzəlişi).
    /// Etiraz axını üçün <see cref="FineReviewUseCase"/>/appeal-lər ayrıca gedir.
    /// <para><b>VƏZİFƏ AYRILIĞI:</b> cəriməni yazan operator onu ləğv edə BİLMƏZ.</para>
    /// </summary>
    public async Task<Fine> ReverseAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid fineId,
        string reason, Money? newAmount = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePublishAsync(scope, actorId, "fine.reverse", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "fine.reverse", ct).ConfigureAwait(false);

        var fine = await _repo.GetByIdAsync(scope, fineId, ct).ConfigureAwait(false);
        if (fine is null || fine.TenantId != tenantId)
            throw new InvalidOperationException($"Cərimə tapılmadı: {fineId}");

        // Wave 9: yükləmədən SONRA store yoxlanır (fine.StoreId method-a ötürülmür — kirlə).
        actorStoreScope.Assert(fine.StoreId, "fine.reverse");

        AssertNotIssuer(actorId, fine);
        fine.Reverse(actorId, now, reason, appealId: null, newAmount: newAmount);
        await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.reversed:{fine.Id}:{fine.Status}", actorId, scope, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>Aylıq icmal ekranında «cavabsız etiraz sayı» — SEC-8 sayğacı.</summary>
    public Task<int> UndecidedAppealCountAsync(Guid tenantId, CancellationToken ct = default) =>
        _queries.UndecidedAppealCountAsync(TenantScope.Create(tenantId), ct);

    private void AssertNotIssuer(Guid actorId, Fine fine)
    {
        if (fine.IssuedBy is null || fine.IssuedBy.Value != actorId) return;
        // Cəriməni yazan onu ləğv edə bilməz — vəzifə ayrılığı (Python `_assert_not_issuer`).
        throw new UnauthorizedAccessException(
            "Öz yazdığınız cəriməyə qərar verə bilməzsiniz (vəzifə ayrılığı).");
    }

    private async Task RequirePublishAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanPublishFines, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_publish_fines» səlahiyyəti yoxdur.");
    }

    // Wave 7 audit tenant izolyasiyası: çağıran metodda tenant əlçatandır — auditScope param kimi ötürülür
    // (əvvəl köməkçi metod Root yazırdı və rədd/permission-denied sətrləri tenant_id NULL düşürdü).
    private async Task<DateTimeOffset> RequireTrustedNowAsync(TenantScope auditScope, Guid actorId, string auditKey, CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == Domain.Attendance.TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"{auditKey}.untrusted_clock", actorId, auditScope, ct).ConfigureAwait(false);
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — cərimə qərarı dayandırıldı.");
        }
        return now;
    }

    // ─── Wave 9 backwards-compat overload-ları — köhnə çağırış AllStores(Root) ilə keçir.
    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<BatchResult> PublishBatchAsync(
        Guid tenantId, Guid actorId, Guid storeId,
        int? appealWindowHours = null,
        CancellationToken ct = default) =>
        PublishBatchAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, storeId, appealWindowHours, ct);

    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<BatchResult> DiscardBatchAsync(
        Guid tenantId, Guid actorId, IReadOnlyCollection<Guid> fineIds, string reason,
        CancellationToken ct = default) =>
        DiscardBatchAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, fineIds, reason, ct);

    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> ReverseAsync(
        Guid tenantId, Guid actorId, Guid fineId,
        string reason, Money? newAmount = null,
        CancellationToken ct = default) =>
        ReverseAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, fineId, reason, newAmount, ct);
}

public sealed record BatchResult(Guid BatchId, IReadOnlyList<Guid> AppliedFineIds);

/// <summary>Fine icmalı üçün toplu sorğular — <see cref="IFineRepository"/>-dən kənarda,
/// çünki onlar Fine aqreqatı QAYTARIR (appeal saymaq isə sayğacdır).</summary>
public interface IFineBatchQueries
{
    /// <remarks>Wave 8 B3: TenantScope overload-una keç — tenant izolyasiyası SEC-008 tələbi.</remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> UndecidedAppealCountAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu sayğac — Root scope halında tenant süzgəci atılır
    /// (vendor cross-tenant icmalı, nadir hal).</summary>
    Task<int> UndecidedAppealCountAsync(KompasOS.Core.Domain.Auth.TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return UndecidedAppealCountAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }
}
