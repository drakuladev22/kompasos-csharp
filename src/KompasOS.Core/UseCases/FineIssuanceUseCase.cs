using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4 — YENİ cərimə yaradılması axını (Python <c>fine_issuance_use_case.py</c> ekvivalenti).
/// <para>
/// <see cref="FineCalculationUseCase"/> yalnız məbləği hesablayır; bu use case
/// hesablanmış məbləğdən (avtomatik gecikmə) və ya operator tərəfindən daxil edilmiş
/// sərbəst məbləğdən (manual foto-sübutlu cərimə) FAKTIKI <see cref="Fine"/> aqreqatı
/// yaradır, repo-ya yazır və domen hadisələrini dispatcher-ə göndərir.
/// </para>
/// <para>
/// <b>İki mənbəyə fərqli metodlar:</b> <see cref="IssueAutoDelayAsync"/> (icazə sorğusuna
/// bağlı, foto tələb etmir) və <see cref="IssueManualAsync"/> (operator müşahidəsi —
/// foto sübutu, cərimə növü, operator ID MƏCBURİDİR). Fərq DB CHECK ilə də zorlanır;
/// use case səviyyəsində iki ayrı imza pozunun sükutla düşməsinin qarşısını alır.
/// </para>
/// <para>
/// <b>İdempotentlik:</b> GUI forma açılışında yaradılan <c>idempotencyKey</c> ilə
/// çağırılır. Repo tərəfindən əvvəlki cərimə tapılarsa, YENİ yaradılış deyil, MÖVCUD
/// aqreqat qaytarılır — D7 audit tapıntısına cavab olaraq.
/// </para>
/// </summary>
public sealed class FineIssuanceUseCase
{
    private readonly IFineRepository _repo;
    private readonly IDomainEventDispatcher _events;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public FineIssuanceUseCase(
        IFineRepository repo,
        IDomainEventDispatcher events,
        IServerClock clock,
        IAuditLog audit)
    {
        _repo = repo;
        _events = events;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>
    /// AUTO_DELAY — 3-STEP axınından gecikmə cəriməsi. Icazə sorğusuna bağlanır (bölmə 4).
    /// Foto sübutu MƏCBUR DEYİL; issuer null (avtomatik cərimə).
    /// </summary>
    public async Task<Fine> IssueAutoDelayAsync(
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        Guid leaveRequestId,
        Money amount,
        Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        CancellationToken ct = default)
    {
        // İdempotentlik ön-yoxlaması: eyni açarla yazılmış cərimə varsa yenidən yaratmırıq.
        var existing = await _repo.FindByIdempotencyKeyAsync(tenantId, idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null) return existing;

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var fine = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            source: FineSource.AutoDelay,
            amount: amount,
            issuedAt: now,
            appealWindowHours: appealWindowHours,
            leaveRequestId: leaveRequestId,
            idempotencyKey: idempotencyKey);

        await _repo.SaveAsync(fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        // Audit istisna udmur (CLAUDE.md §5) — hardcoded sətir sabit kodlanmır, dbKey deyil.
        await _audit.WriteAsync($"fine.issued.auto_delay:{fine.Id}", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>
    /// MANUAL_CAMERA — Kamera Operatorunun müşahidəsi. Foto sübutu, cərimə növü, operator ID
    /// MƏCBURİDİR (aqreqat konstruktoru yoxlayır; use case tərəfindən buraya baş vurulmur).
    /// </summary>
    public async Task<Fine> IssueManualAsync(
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        Guid operatorId,
        Guid fineTypeId,
        Money amount,
        string photoEvidenceUrl,
        Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        CancellationToken ct = default)
    {
        var existing = await _repo.FindByIdempotencyKeyAsync(tenantId, idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null) return existing;

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var fine = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            source: FineSource.ManualCamera,
            amount: amount,
            issuedAt: now,
            appealWindowHours: appealWindowHours,
            fineTypeId: fineTypeId,
            issuedBy: operatorId,
            photoEvidenceUrl: photoEvidenceUrl,
            idempotencyKey: idempotencyKey);

        await _repo.SaveAsync(fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.issued.manual:{fine.Id}", operatorId, TenantScope.Root, ct).ConfigureAwait(false);
        return fine;
    }
}
