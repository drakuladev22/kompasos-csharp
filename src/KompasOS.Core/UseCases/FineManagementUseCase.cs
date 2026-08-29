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
/// </summary>
public sealed class FineManagementUseCase
{
    private readonly IFineRepository _repo;
    private readonly IFineBatchQueries _queries;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public FineManagementUseCase(
        IFineRepository repo, IFineBatchQueries queries,
        IPermissionService permissions, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo; _queries = queries; _permissions = permissions;
        _clock = clock; _events = events; _audit = audit;
    }

    /// <summary>«Bütün Filiallara Göndər» — bir mağazanın gözləyən icmalını toplu nəşr edir.</summary>
    public async Task<BatchResult> PublishBatchAsync(
        Guid tenantId, Guid actorId, Guid storeId,
        int? appealWindowHours = null,
        CancellationToken ct = default)
    {
        await RequirePublishAsync(actorId, "fine.publish_batch", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(actorId, "fine.publish_batch", ct).ConfigureAwait(false);
        var batchId = Guid.NewGuid();

        var pending = await _repo.ListPendingReviewAsync(tenantId, storeId, ct).ConfigureAwait(false);
        var applied = new List<Guid>();
        foreach (var fine in pending)
        {
            if (fine.TenantId != tenantId) continue;
            fine.Publish(actorId, now, appealWindowHours, batchId);
            await _repo.SaveAsync(fine, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
            applied.Add(fine.Id);
        }
        await _audit.WriteAsync($"fine.batch.published:{batchId}:{applied.Count}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return new BatchResult(batchId, applied);
    }

    /// <summary>İcmalda toplu «Sil» — cərimə heç vaxt işçiyə görünmür.</summary>
    public async Task<BatchResult> DiscardBatchAsync(
        Guid tenantId, Guid actorId, IReadOnlyCollection<Guid> fineIds, string reason,
        CancellationToken ct = default)
    {
        await RequirePublishAsync(actorId, "fine.discard_batch", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(actorId, "fine.discard_batch", ct).ConfigureAwait(false);
        var batchId = Guid.NewGuid();

        var applied = new List<Guid>();
        foreach (var id in fineIds)
        {
            var fine = await _repo.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (fine is null || fine.TenantId != tenantId) continue;
            fine.DiscardInReview(actorId, now, reason, batchId);
            await _repo.SaveAsync(fine, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
            applied.Add(id);
        }
        await _audit.WriteAsync($"fine.batch.discarded:{batchId}:{applied.Count}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return new BatchResult(batchId, applied);
    }

    /// <summary>
    /// Nəşr olunmuş cəriməni etirazdan KƏNAR yollarla ləğv/azaldır (idarə qərarı, HR düzəlişi).
    /// Etiraz axını üçün <see cref="FineReviewUseCase"/>/appeal-lər ayrıca gedir.
    /// <para><b>VƏZİFƏ AYRILIĞI:</b> cəriməni yazan operator onu ləğv edə BİLMƏZ.</para>
    /// </summary>
    public async Task<Fine> ReverseAsync(
        Guid tenantId, Guid actorId, Guid fineId,
        string reason, Money? newAmount = null,
        CancellationToken ct = default)
    {
        await RequirePublishAsync(actorId, "fine.reverse", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(actorId, "fine.reverse", ct).ConfigureAwait(false);

        var fine = await _repo.GetByIdAsync(fineId, ct).ConfigureAwait(false);
        if (fine is null || fine.TenantId != tenantId)
            throw new InvalidOperationException($"Cərimə tapılmadı: {fineId}");

        AssertNotIssuer(actorId, fine);
        fine.Reverse(actorId, now, reason, appealId: null, newAmount: newAmount);
        await _repo.SaveAsync(fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.reversed:{fine.Id}:{fine.Status}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>Aylıq icmal ekranında «cavabsız etiraz sayı» — SEC-8 sayğacı.</summary>
    public Task<int> UndecidedAppealCountAsync(Guid tenantId, CancellationToken ct = default) =>
        _queries.UndecidedAppealCountAsync(tenantId, ct);

    private void AssertNotIssuer(Guid actorId, Fine fine)
    {
        if (fine.IssuedBy is null || fine.IssuedBy.Value != actorId) return;
        // Cəriməni yazan onu ləğv edə bilməz — vəzifə ayrılığı (Python `_assert_not_issuer`).
        throw new UnauthorizedAccessException(
            "Öz yazdığınız cəriməyə qərar verə bilməzsiniz (vəzifə ayrılığı).");
    }

    private async Task RequirePublishAsync(Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(actorId, Permission.CanPublishFines, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_publish_fines» səlahiyyəti yoxdur.");
    }

    private async Task<DateTimeOffset> RequireTrustedNowAsync(Guid actorId, string auditKey, CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == Domain.Attendance.TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"{auditKey}.untrusted_clock", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — cərimə qərarı dayandırıldı.");
        }
        return now;
    }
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
