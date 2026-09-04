using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Exceptions;

/// <summary>
/// SPEC Faza 3 — Vahid İstisna Motoru (Python <c>exception_engine.py</c> kompakt köçürməsi).
/// <para>
/// <b>DEDUPE:</b> planlaşdırılmış aşkarlama eyni tapıntıyı hər gecə görəcək —
/// <see cref="IExceptionRepository.FindByDedupeKeyAsync"/> onu YENİDƏN yaratmır.
/// </para>
/// <para>
/// <b>İstisna cəriməyə çevrilmir</b> — sadəcə «buna insan baxsın» siqnalı. Rədd (Dismiss)
/// və Reviewed ayrı statusdur: rədd insan qərarıdır, cavabsız qalmış isə heç kimin qərarı deyil.
/// </para>
/// </summary>
public sealed class ExceptionEngineUseCase
{
    private readonly IExceptionRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public ExceptionEngineUseCase(
        IExceptionRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>Yeni istisna tapıntısı — dedupe açarı ilə eyni sətir mövcuddursa YENİDƏN yaratmır.</summary>
    public async Task<ExceptionRaiseResult> RaiseAsync(
        Guid tenantId, string source, Guid employeeId, Guid storeId, string detail,
        ExceptionSeverity severity = ExceptionSeverity.Medium,
        IReadOnlyDictionary<string, object>? context = null,
        string? dedupeKey = null,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExceptionRaiseResult(ExceptionEngineOutcome.UntrustedClock, null, Deduped: false);

        // Dedupe: eyni açar → əvvəlki sətir qaytarılır, yeni yaradılmır.
        if (!string.IsNullOrEmpty(dedupeKey))
        {
            var existing = await _repo.FindByDedupeKeyAsync(tenantId, source, dedupeKey!, ct).ConfigureAwait(false);
            if (existing is not null)
                return new ExceptionRaiseResult(ExceptionEngineOutcome.Ok, existing, Deduped: true);
        }

        ExceptionRecord record;
        try
        {
            record = new ExceptionRecord(
                exceptionId: Guid.NewGuid(), tenantId: tenantId,
                source: source, employeeId: employeeId, storeId: storeId,
                detail: detail, createdAt: now,
                context: context, severity: severity, dedupeKey: dedupeKey);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("exception.raise.invalid", null, auditScope, ct).ConfigureAwait(false);
            return new ExceptionRaiseResult(ExceptionEngineOutcome.InvalidInput, null, Deduped: false);
        }

        await _repo.SaveAsync(record, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"exception.raise.{source}", null, auditScope, ct).ConfigureAwait(false);
        return new ExceptionRaiseResult(ExceptionEngineOutcome.Ok, record, Deduped: false);
    }

    public async Task<ExceptionReviewResult> MarkReviewedAsync(
        Guid tenantId, Guid exceptionId, Guid reviewedBy, string? note = null, int minNoteLength = ExceptionRecord.DefaultMinReviewNoteLength,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExceptionReviewResult(ExceptionEngineOutcome.UntrustedClock, null);

        var record = await _repo.GetByIdAsync(tenantId, exceptionId, ct).ConfigureAwait(false);
        if (record is null) return new ExceptionReviewResult(ExceptionEngineOutcome.NotFound, null);

        try { record.MarkReviewed(reviewedBy, now, note, minNoteLength); }
        catch (InvalidOperationException)
        {
            return new ExceptionReviewResult(ExceptionEngineOutcome.InvalidState, record);
        }

        await _repo.SaveAsync(record, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("exception.reviewed", reviewedBy, auditScope, ct).ConfigureAwait(false);
        return new ExceptionReviewResult(ExceptionEngineOutcome.Ok, record);
    }

    public async Task<ExceptionReviewResult> DismissAsync(
        Guid tenantId, Guid exceptionId, Guid reviewedBy, string note,
        int minNoteLength = ExceptionRecord.DefaultMinReviewNoteLength,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ExceptionReviewResult(ExceptionEngineOutcome.UntrustedClock, null);

        var record = await _repo.GetByIdAsync(tenantId, exceptionId, ct).ConfigureAwait(false);
        if (record is null) return new ExceptionReviewResult(ExceptionEngineOutcome.NotFound, null);

        try { record.Dismiss(reviewedBy, now, note, minNoteLength); }
        catch (InvalidOperationException)
        {
            return new ExceptionReviewResult(ExceptionEngineOutcome.InvalidState, record);
        }

        await _repo.SaveAsync(record, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("exception.dismissed", reviewedBy, auditScope, ct).ConfigureAwait(false);
        return new ExceptionReviewResult(ExceptionEngineOutcome.Ok, record);
    }

    public Task<IReadOnlyList<ExceptionRecord>> ListInboxAsync(
        Guid tenantId, ExceptionSeverity minSeverity, int pageSize,
        CancellationToken ct = default) =>
        _repo.ListOpenAsync(tenantId, minSeverity, pageSize, ct);
}

public enum ExceptionEngineOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
}

public sealed record ExceptionRaiseResult(
    ExceptionEngineOutcome Outcome, ExceptionRecord? Record, bool Deduped);

public sealed record ExceptionReviewResult(
    ExceptionEngineOutcome Outcome, ExceptionRecord? Record);
