using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Offboarding;

/// <summary>
/// SPEC v2 Faza 3.4 — Offboarding checklist axını (Python <c>offboarding_checklist.py</c> köçürməsi).
/// <para>
/// <b>Deaktivasiyanı BLOKLAMIR</b> — «işdən çıxarma hüquqi faktdır». Deaktivasiya uğurla bitdikdən
/// SONRA yaradılır. <see cref="EmployeeOffboardingChecklist.Complete"/> is_blocking bəndlər həll
/// olunmadıqda rədd edir.
/// </para>
/// </summary>
public sealed class OffboardingChecklistUseCase
{
    private readonly IOffboardingChecklistRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public OffboardingChecklistUseCase(
        IOffboardingChecklistRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>Deaktivasiyadan SONRA — checklist yaradılır (IN_PROGRESS).
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration (AllStores tələbi):</b> Offboarding
    /// HR proseduresidir — <c>can_manage_employee_documents</c>/<c>can_offboard</c> Store
    /// Manager-a defolt verilmir. Scope struktur ikinci qatdır: HR/CEO/Root AllStores;
    /// başqa scope-lar üçün əməliyyat mənasızdır (checklist «şəbəkə HR» səviyyəlidir).
    /// </para>
    /// </summary>
    public async Task<OffboardingResult> CreateAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid employeeId, Guid initiatedBy,
        IEnumerable<OffboardingChecklistItem> items,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("offboarding.create");
        return await CreateInternalAsync(tenantId, employeeId, initiatedBy, items, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — offboarding AllStores mütləq tələbdir.")]
    public Task<OffboardingResult> CreateAsync(
        Guid tenantId, Guid employeeId, Guid initiatedBy,
        IEnumerable<OffboardingChecklistItem> items,
        CancellationToken ct = default) =>
        CreateInternalAsync(tenantId, employeeId, initiatedBy, items, ct);

    private async Task<OffboardingResult> CreateInternalAsync(
        Guid tenantId, Guid employeeId, Guid initiatedBy,
        IEnumerable<OffboardingChecklistItem> items,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OffboardingResult(OffboardingOutcome.UntrustedClock, null);

        // İkinci açıq checklist yaradılmasın (idempotency).
        var existing = await _repo.FindOpenForEmployeeAsync(tenantId, employeeId, ct).ConfigureAwait(false);
        if (existing is not null)
            return new OffboardingResult(OffboardingOutcome.AlreadyOpen, existing);

        var checklist = new EmployeeOffboardingChecklist(
            checklistId: Guid.NewGuid(), tenantId: tenantId,
            employeeId: employeeId, initiatedBy: initiatedBy,
            createdAt: now, updatedAt: now, items: items);

        await _repo.SaveAsync(checklist, ct).ConfigureAwait(false);
        await _audit.WriteAsync("offboarding.created", initiatedBy, auditScope, ct).ConfigureAwait(false);
        return new OffboardingResult(OffboardingOutcome.Ok, checklist);
    }

    /// <summary>Wave 13 D9: HR AllStores tələbi (checklist bəndinə cavab).</summary>
    public async Task<OffboardingResult> AnswerItemAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid checklistId, Guid itemId, bool passed, string? notes = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("offboarding.answer_item");
        return await AnswerItemInternalAsync(tenantId, checklistId, itemId, passed, notes, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — offboarding AllStores mütləq tələbdir.")]
    public Task<OffboardingResult> AnswerItemAsync(
        Guid tenantId, Guid checklistId, Guid itemId, bool passed, string? notes = null,
        CancellationToken ct = default) =>
        AnswerItemInternalAsync(tenantId, checklistId, itemId, passed, notes, ct);

    private async Task<OffboardingResult> AnswerItemInternalAsync(
        Guid tenantId, Guid checklistId, Guid itemId, bool passed, string? notes,
        CancellationToken ct)
    {
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OffboardingResult(OffboardingOutcome.UntrustedClock, null);

        var checklist = await _repo.GetByIdAsync(tenantId, checklistId, ct).ConfigureAwait(false);
        if (checklist is null) return new OffboardingResult(OffboardingOutcome.NotFound, null);

        OffboardingChecklistItem answered;
        try { answered = checklist.AnswerItem(itemId, passed, now, notes); }
        catch (InvalidOperationException)
        {
            return new OffboardingResult(OffboardingOutcome.InvalidState, checklist);
        }

        await _repo.SaveAsync(checklist, ct).ConfigureAwait(false);

        // AUDİT — bənd cavabı da yazılır.
        //
        // NƏ SINMIŞDI: yalnız `created` və `completed` audit olunurdu. Halbuki mübahisədə
        // lazım olan məhz BƏND cavabıdır: «son əməkhaqqı hesablandı — bəli, kim tərəfindən,
        // nə vaxt». Onsuz jurnalda yalnız «proses başladı» və «proses bitdi» qalırdı,
        // aradakı qərarlar isə heç yerdə görünmürdü.
        //
        // Açar bloklayıcı bənd üçün AYRIDIR: bloklayıcı bəndin «keçmədi» olması prosesi
        // dayandırır və jurnalda süzülə bilən olmalıdır.
        var key = answered.IsBlocking
            ? (passed ? "offboarding.item.blocking_passed" : "offboarding.item.blocking_failed")
            : (passed ? "offboarding.item.passed" : "offboarding.item.failed");
        await _audit.WriteAsync(key, checklist.InitiatedBy, auditScope, ct).ConfigureAwait(false);

        return new OffboardingResult(OffboardingOutcome.Ok, checklist);
    }

    /// <summary>Bütün blok bəndləri həll olunmayana qədər Complete rədd edir.
    /// <para>Wave 13 D9: HR AllStores tələbi.</para></summary>
    public async Task<OffboardingResult> CompleteAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid checklistId, Guid completedBy,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("offboarding.complete");
        return await CompleteInternalAsync(tenantId, checklistId, completedBy, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — offboarding AllStores mütləq tələbdir.")]
    public Task<OffboardingResult> CompleteAsync(
        Guid tenantId, Guid checklistId, Guid completedBy,
        CancellationToken ct = default) =>
        CompleteInternalAsync(tenantId, checklistId, completedBy, ct);

    private async Task<OffboardingResult> CompleteInternalAsync(
        Guid tenantId, Guid checklistId, Guid completedBy,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OffboardingResult(OffboardingOutcome.UntrustedClock, null);

        var checklist = await _repo.GetByIdAsync(tenantId, checklistId, ct).ConfigureAwait(false);
        if (checklist is null) return new OffboardingResult(OffboardingOutcome.NotFound, null);

        try { checklist.Complete(completedBy, now); }
        catch (ChecklistNotCompletableException)
        {
            await _audit.WriteAsync("offboarding.complete.blocked", completedBy, auditScope, ct).ConfigureAwait(false);
            return new OffboardingResult(OffboardingOutcome.BlockingItemsRemain, checklist);
        }
        catch (InvalidOperationException)
        {
            return new OffboardingResult(OffboardingOutcome.InvalidState, checklist);
        }

        await _repo.SaveAsync(checklist, ct).ConfigureAwait(false);
        await _audit.WriteAsync("offboarding.completed", completedBy, auditScope, ct).ConfigureAwait(false);
        return new OffboardingResult(OffboardingOutcome.Ok, checklist);
    }
}

public enum OffboardingOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidState = 3,
    AlreadyOpen = 4,
    BlockingItemsRemain = 5,
}

public sealed record OffboardingResult(OffboardingOutcome Outcome, EmployeeOffboardingChecklist? Checklist);
