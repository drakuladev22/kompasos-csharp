using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.FieldReports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.FieldReports;

/// <summary>
/// SPEC Faza 3 — Sahə hesabatı axını (Python <c>field_reports.py</c> kompakt köçürməsi).
/// <para>
/// <b>Bir aqreqat, iki şablon:</b> Mağaza auditi və insident bildirişi eyni axından keçir;
/// şablon fərqi <c>report_type</c>-dədir. UseCase kod içində <c>if report_type == "STORE_AUDIT"</c> etmir.
/// </para>
/// </summary>
public sealed class FieldReportUseCase
{
    private readonly IFieldReportRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// #61 — sahə hesabatının icazə qapıları.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>can_report_incident</c> və <c>can_conduct_store_audit</c>
    /// kataloqda vardı, lakin bütün kod bazasında onlara bir dəfə də baxılmırdı. Use-case-in
    /// yeganə qapısı <see cref="StoreScope"/> idi — yəni öz mağazasına çıxışı olan İSTƏNİLƏN
    /// işçi audit hesabatını BAĞLAYA da bilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>İki bayraq, iki fərqli iş:</b> bildirmək (satıcı da bacarır) ilə hesabatı
    /// QƏRARA BAĞLAMAQ (yalnız idarəçi) eyni hüquq deyil. Ona görə təqdim iki bayraqdan
    /// birini, icra/bağlama isə YALNIZ <c>can_conduct_store_audit</c>-i tələb edir.
    /// </para>
    ///
    /// <para>
    /// <b>Şablon fərqi qapıda YOXDUR:</b> aqreqatın başlığındakı qayda («kod içində
    /// <c>if report_type == "STORE_AUDIT"</c> olmamalıdır») burada da qorunur — icazə
    /// hesabatın NÖVÜNƏ görə deyil, ƏMƏLİYYATA görə seçilir.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    /// <summary>
    /// Ekran siyahısı. Qapı «bağlama» bayrağıdır: təqdim edən işçi öz hesabatını kioskda
    /// görür, idarəetmə növbəsi isə audit aparana aiddir.
    /// </summary>
    public async Task<IReadOnlyList<FieldReport>> ListAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid actorId,
        Guid? storeId = null, bool openOnly = true, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (storeId is Guid sid) actorStoreScope.Assert(sid, "field_report.list");

        await RequireAsync(TenantScope.Create(tenantId), actorId,
                           Permission.CanConductStoreAudit, "field_report.list", ct).ConfigureAwait(false);
        return await _repo.ListAsync(tenantId, storeId, openOnly, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Fail-closed qapı; rədd edilən cəhd audit-ə yazılır.</summary>
    private async Task RequireAsync(
        TenantScope scope, Guid actorId, Permission permission, string operation, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, permission, ct).ConfigureAwait(false))
            return;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            $"Bu əməliyyat üçün `{PermissionCatalog.DbKey(permission)}` icazəsi tələb olunur.");
    }

    /// <summary>Təqdim üçün İKİ bayraqdan biri kifayətdir — bax sinif daxilindəki əsaslandırma.</summary>
    private async Task RequireReporterAsync(TenantScope scope, Guid actorId, CancellationToken ct)
    {
        if (await _permissions
                .HasPermissionAsync(scope, actorId, Permission.CanReportIncident, ct).ConfigureAwait(false)
            || await _permissions
                .HasPermissionAsync(scope, actorId, Permission.CanConductStoreAudit, ct).ConfigureAwait(false))
            return;

        await _audit.WriteAsync("field_report.submit.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            "Sahə hesabatı üçün `can_report_incident` və ya `can_conduct_store_audit` icazəsi tələb olunur.");
    }

    public FieldReportUseCase(
        IFieldReportRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        IPermissionService permissions)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    // ─────────────────────────── SUBMIT ─────────────────────────── //

    /// <summary>
    /// Sahə hesabatı göndərir. Wave 13 D9: <paramref name="storeId"/> aktorun scope-unda olmalıdır.
    /// </summary>
    public async Task<FieldReportResult> SubmitAsync(
        StoreScope actorStoreScope,
        Guid tenantId, string reportType, string category,
        Guid storeId, Guid reportedBy, string detail,
        IEnumerable<FieldReportChecklistItem>? items = null,
        IEnumerable<string>? photoRefs = null,
        int minDetailLength = FieldReport.SchemaMinDetailLength,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(storeId, "field_report.submit");
        await RequireReporterAsync(TenantScope.Create(tenantId), reportedBy, ct).ConfigureAwait(false);
        return await SubmitInternalAsync(tenantId, reportType, category, storeId, reportedBy, detail, items, photoRefs, minDetailLength, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — sahə hesabatı mağaza scope check tələb edir.")]
    public Task<FieldReportResult> SubmitAsync(
        Guid tenantId, string reportType, string category,
        Guid storeId, Guid reportedBy, string detail,
        IEnumerable<FieldReportChecklistItem>? items = null,
        IEnumerable<string>? photoRefs = null,
        int minDetailLength = FieldReport.SchemaMinDetailLength,
        CancellationToken ct = default) =>
        SubmitInternalAsync(tenantId, reportType, category, storeId, reportedBy, detail, items, photoRefs, minDetailLength, ct);

    private async Task<FieldReportResult> SubmitInternalAsync(
        Guid tenantId, string reportType, string category,
        Guid storeId, Guid reportedBy, string detail,
        IEnumerable<FieldReportChecklistItem>? items,
        IEnumerable<string>? photoRefs,
        int minDetailLength,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new FieldReportResult(FieldReportOutcome.UntrustedClock, null);

        FieldReport report;
        try
        {
            report = new FieldReport(
                reportId: Guid.NewGuid(), tenantId: tenantId,
                reportType: reportType, category: category,
                storeId: storeId, reportedBy: reportedBy, detail: detail,
                createdAt: now, updatedAt: now,
                photoRefs: photoRefs, items: items,
                minDetailLength: minDetailLength);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("field_report.submit.invalid", reportedBy, auditScope, ct).ConfigureAwait(false);
            return new FieldReportResult(FieldReportOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(report, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(report.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("field_report.submit.recorded", reportedBy, auditScope, ct).ConfigureAwait(false);
        return new FieldReportResult(FieldReportOutcome.Ok, report);
    }

    // ─────────────────────────── ADD PHOTO ─────────────────────────── //

    /// <summary>Foto əlavə edir (dedupe, max qorunma daxildə).</summary>
    public async Task<FieldReportResult> AddPhotoAsync(
        Guid tenantId, Guid reportId, string photoRef,
        int maxPhotos = FieldReport.FallbackMaxPhotos,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new FieldReportResult(FieldReportOutcome.UntrustedClock, null);

        var report = await _repo.GetByIdAsync(tenantId, reportId, ct).ConfigureAwait(false);
        if (report is null) return new FieldReportResult(FieldReportOutcome.NotFound, null);

        try { report.AddPhoto(photoRef, now, maxPhotos); }
        catch (InvalidOperationException)
        {
            return new FieldReportResult(FieldReportOutcome.InvalidState, report);
        }

        await _repo.SaveAsync(report, ct).ConfigureAwait(false);
        return new FieldReportResult(FieldReportOutcome.Ok, report);
    }

    // ─────────────────────────── START PROGRESS ─────────────────────────── //

    public async Task<FieldReportResult> StartProgressAsync(
        Guid tenantId, Guid reportId, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new FieldReportResult(FieldReportOutcome.UntrustedClock, null);

        var report = await _repo.GetByIdAsync(tenantId, reportId, ct).ConfigureAwait(false);
        if (report is null) return new FieldReportResult(FieldReportOutcome.NotFound, null);

        try { report.StartProgress(now); }
        catch (InvalidOperationException)
        {
            return new FieldReportResult(FieldReportOutcome.InvalidState, report);
        }

        await _repo.SaveAsync(report, ct).ConfigureAwait(false);
        return new FieldReportResult(FieldReportOutcome.Ok, report);
    }

    // ─────────────────────────── CLOSE (RESOLVED/DISMISSED) ─────────────────────────── //

    /// <summary>Hesabatı bağlayır. Wave 13 D9: hesabatın StoreId-si scope-da olmalıdır.</summary>
    public async Task<FieldReportResult> CloseAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid reportId, FieldReportStatus status,
        Guid closedBy, string note,
        int minNoteLength = FieldReport.SchemaMinDetailLength,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, reportId, ct).ConfigureAwait(false);
        if (loaded is null) return new FieldReportResult(FieldReportOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "field_report.close");
        await RequireAsync(TenantScope.Create(tenantId), closedBy,
                           Permission.CanConductStoreAudit, "field_report.close", ct).ConfigureAwait(false);
        return await CloseInternalAsync(tenantId, reportId, status, closedBy, note, minNoteLength, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — hesabat bağlama mağaza scope check tələb edir.")]
    public Task<FieldReportResult> CloseAsync(
        Guid tenantId, Guid reportId, FieldReportStatus status,
        Guid closedBy, string note,
        int minNoteLength = FieldReport.SchemaMinDetailLength,
        CancellationToken ct = default) =>
        CloseInternalAsync(tenantId, reportId, status, closedBy, note, minNoteLength, ct);

    private async Task<FieldReportResult> CloseInternalAsync(
        Guid tenantId, Guid reportId, FieldReportStatus status,
        Guid closedBy, string note,
        int minNoteLength,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new FieldReportResult(FieldReportOutcome.UntrustedClock, null);

        var report = await _repo.GetByIdAsync(tenantId, reportId, ct).ConfigureAwait(false);
        if (report is null) return new FieldReportResult(FieldReportOutcome.NotFound, null);

        try { report.Close(status, closedBy, note, now, minNoteLength); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("field_report.close.invalid", closedBy, auditScope, ct).ConfigureAwait(false);
            return new FieldReportResult(FieldReportOutcome.InvalidState, report);
        }

        await _repo.SaveAsync(report, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"field_report.close.{status}", closedBy, auditScope, ct).ConfigureAwait(false);
        return new FieldReportResult(FieldReportOutcome.Ok, report);
    }
}

public enum FieldReportOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
}

public sealed record FieldReportResult(FieldReportOutcome Outcome, FieldReport? Report);
