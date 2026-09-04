using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.SalesPoints;

/// <summary>
/// SPEC bölmə 6 — Satış xalları axını (Python <c>sales_points.py</c> kompakt köçürməsi).
/// <para>
/// <b>Cərimə modeli ilə eynilik:</b> fiziki UPDATE yoxdur — <see cref="Correct"/> orijinal dəyəri saxlayır.
/// M-6: EXPIRED etirazı da qərara bağlana bilər (aqreqat qatında).
/// </para>
/// </summary>
public sealed class SalesPointsUseCase
{
    private readonly IPointsEntryRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly ISystemLimits _limits;

    /// <param name="limits">
    /// <b>Y-32 — MƏCBURİDİR:</b> <c>SALES_POINTS_DISPUTE_WINDOW_HOURS</c> Root parametri
    /// əvvəl HEÇ KİM tərəfindən oxunmurdu — pəncərə sabit 72 saat idi və sahibkar dəyəri
    /// dəyişəndə heç nə baş vermirdi (ölü açar). Etiraz pəncərəsi işçinin xalını (yəni
    /// pulunu) mübahisə etmə hüququdur, ona görə mənbə opsional asılılıq ola bilməz.
    /// </param>
    public SalesPointsUseCase(
        IPointsEntryRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        ISystemLimits limits)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    /// <summary>
    /// Y-32 — tenant-ın xal etiraz pəncərəsi (saat).
    /// <para>
    /// <b>Sətrin ÖZÜNƏ yazılır</b> (<see cref="PointsEntry.DisputeWindowHours"/>), çünki
    /// pəncərə <c>awarded_at</c>-dan sayılır: sonradan dəyişən Root dəyəri ARTIQ yazılmış
    /// sətirlərin müddətini geriyə dönüb uzatmamalı/qısaltmamalıdır (Python
    /// <c>_dispute_window_hours</c> ilə eyni əsaslandırma).
    /// </para>
    /// <para>
    /// Qüsurlu (≤0) dəyər SPEC defoltuna düşür — sıfır pəncərə işçinin etiraz hüququnu
    /// tamamilə silərdi (cərimə pəncərəsi ilə eyni normallaşdırma).
    /// </para>
    /// </summary>
    private async Task<int> ResolveDisputeWindowHoursAsync(TenantScope scope, CancellationToken ct)
    {
        var hours = await _limits
            .GetIntAsync(scope, SystemLimitKey.SalesPointsDisputeWindowHours, ct)
            .ConfigureAwait(false);
        return hours > 0 ? hours : PointsEntry.DefaultDisputeWindowHours;
    }

    /// <summary>
    /// Satış xalı verir. Wave 13 D9: <paramref name="storeId"/> aktorun scope-unda olmalıdır.
    /// </summary>
    public async Task<PointsResult> AwardAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        int? disputeWindowHours = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(storeId, "points.award");
        return await AwardInternalAsync(tenantId, employeeId, storeId, points, confidence, salesTransactionId, grossAmount, disputeWindowHours, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> AwardAsync(
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        int? disputeWindowHours = null,
        CancellationToken ct = default) =>
        AwardInternalAsync(tenantId, employeeId, storeId, points, confidence, salesTransactionId, grossAmount, disputeWindowHours, ct);

    /// <param name="disputeWindowHours"><c>null</c> = tenant parametrindən oxu (normal yol).
    /// Açıq dəyər yalnız miqrasiya/idxal kimi sətrin öz tarixi pəncərəsi bilinən hallar üçündür.</param>
    private async Task<PointsResult> AwardInternalAsync(
        Guid tenantId, Guid employeeId, Guid storeId, int points,
        MatchConfidence confidence,
        Guid? salesTransactionId, Money? grossAmount,
        int? disputeWindowHours,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        // Senior review #19 fix: use-case-də range check yoxdur (aqreqat daxildə edir amma
        // aqreqata çatanadək çağıran int.MinValue göndərə bilir). Ağıllı sərhəd:
        // bir əməliyyatda 100 000 xaldan çox verilə bilməz (məntiqli iş aralığı).
        if (points < -100_000 || points > 100_000)
            throw new ArgumentOutOfRangeException(nameof(points),
                $"Points sərhəddən kənardır ({points}). -100000..100000 aralığında olmalıdır.");

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        // Y-32: pəncərə YARADILIŞ anında dondurulur — Root sonradan dəyəri dəyişsə artıq
        // verilmiş xalların müddəti geriyə dönüb dəyişmir.
        var effectiveWindowHours = disputeWindowHours
            ?? await ResolveDisputeWindowHoursAsync(auditScope, ct).ConfigureAwait(false);

        PointsEntry entry;
        try
        {
            entry = new PointsEntry(
                entryId: Guid.NewGuid(), tenantId: tenantId,
                employeeId: employeeId, storeId: storeId,
                points: points, awardedAt: now,
                confidence: confidence, salesTransactionId: salesTransactionId,
                grossAmount: grossAmount, disputeWindowHours: effectiveWindowHours);
        }
        catch (InvalidPointsException) { return new PointsResult(PointsOutcome.InvalidPoints, null); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidInput, null); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync("points.award", employeeId, auditScope, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> OpenDisputeAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, string reason, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.open_dispute");
        return await OpenDisputeInternalAsync(tenantId, entryId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> OpenDisputeAsync(
        Guid tenantId, Guid entryId, string reason, CancellationToken ct = default) =>
        OpenDisputeInternalAsync(tenantId, entryId, reason, ct);

    private async Task<PointsResult> OpenDisputeInternalAsync(
        Guid tenantId, Guid entryId, string reason, CancellationToken ct)
    {
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.OpenDispute(reason, now); }
        catch (InvalidOperationException)
        {
            return new PointsResult(PointsOutcome.InvalidState, entry);
        }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        // BUG FIX (audit boşluğu): etiraz açılışı audit-ə YAZILMIRDI — yalnız `Award` yazırdı.
        // CLAUDE.md §5 qırmızı xətti: "hər manual override, DB switch və ETİRAZ QƏRARI
        // dəyişilməz audit log-a yazılır". Subyekt işçidir (etirazı o açır).
        await _audit.WriteAsync($"points.dispute.opened:{entry.Id}", entry.EmployeeId, auditScope, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> CorrectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.correct");
        return await CorrectInternalAsync(tenantId, entryId, newPoints, decidedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> CorrectAsync(
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct = default) =>
        CorrectInternalAsync(tenantId, entryId, newPoints, decidedBy, reason, ct);

    private async Task<PointsResult> CorrectInternalAsync(
        Guid tenantId, Guid entryId, int newPoints, Guid decidedBy, string reason,
        CancellationToken ct)
    {
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        var previousPoints = entry.Points;

        try { entry.Correct(newPoints, decidedBy, now, reason); }
        catch (InvalidPointsException) { return new PointsResult(PointsOutcome.InvalidPoints, entry); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidState, entry); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        // BUG FIX (audit boşluğu): `decidedBy` parametr kimi gəlirdi və HEÇ YERƏ yazılmırdı —
        // "kim düzəltdi" sualı cavabsız qalırdı. Subyekt QƏRARI VERƏNDİR (etiraz qərarının
        // məsuliyyət daşıyıcısı); köhnə/yeni dəyər action sətrində görünür.
        await _audit.WriteAsync(
            $"points.appeal.corrected:{entry.Id}:{previousPoints}->{newPoints}",
            decidedBy, auditScope, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> ReverseAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.reverse");
        return await ReverseInternalAsync(tenantId, entryId, decidedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> ReverseAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default) =>
        ReverseInternalAsync(tenantId, entryId, decidedBy, reason, ct);

    private async Task<PointsResult> ReverseInternalAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct)
    {
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.Reverse(decidedBy, now, reason); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidState, entry); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        // BUG FIX (audit boşluğu): tam ləğv — xalın effektiv dəyərini sıfırlayan ƏN SƏRT qərar,
        // amma audit izi yox idi. Orijinal sətir silinmir (REVERSED status əlavə olunur),
        // audit sətri isə "kim ləğv etdi"ni sabitləyir.
        await _audit.WriteAsync($"points.appeal.reversed:{entry.Id}", decidedBy, auditScope, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }

    /// <summary>Wave 13 D9: entry.StoreId scope-da olmalıdır.</summary>
    public async Task<PointsResult> RejectDisputeAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (loaded is null) return new PointsResult(PointsOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "points.reject_dispute");
        return await RejectDisputeInternalAsync(tenantId, entryId, decidedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sales points mağaza scope check tələb edir.")]
    public Task<PointsResult> RejectDisputeAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct = default) =>
        RejectDisputeInternalAsync(tenantId, entryId, decidedBy, reason, ct);

    private async Task<PointsResult> RejectDisputeInternalAsync(
        Guid tenantId, Guid entryId, Guid decidedBy, string reason,
        CancellationToken ct)
    {
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new PointsResult(PointsOutcome.UntrustedClock, null);

        var entry = await _repo.GetByIdAsync(tenantId, entryId, ct).ConfigureAwait(false);
        if (entry is null) return new PointsResult(PointsOutcome.NotFound, null);

        try { entry.RejectDispute(decidedBy, now, reason); }
        catch (InvalidOperationException) { return new PointsResult(PointsOutcome.InvalidState, entry); }

        await _repo.SaveAsync(entry, ct).ConfigureAwait(false);
        // BUG FIX (audit boşluğu): RƏDD qərarı da audit tələb edir — «kim nə istədi və kim
        // imtina etdi» sualı sonradan cavablana bilməlidir (təsdiq qədər vacib, bəlkə daha da).
        await _audit.WriteAsync($"points.appeal.rejected:{entry.Id}", decidedBy, auditScope, ct).ConfigureAwait(false);
        return new PointsResult(PointsOutcome.Ok, entry);
    }
}

public enum PointsOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    InvalidPoints = 5,
}

public sealed record PointsResult(PointsOutcome Outcome, PointsEntry? Entry);
