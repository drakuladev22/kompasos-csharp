using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 7 — İşçi sənədləri idarəetməsi (Python <c>employee_documents.py</c> köçürməsi).
/// <para>
/// <b>Fiziki DELETE yoxdur:</b> müddəti bitmiş sənəd keçmiş növbə təyinatının niyə icazəli
/// olduğunu SÜBUT edir. Soft delete (<see cref="EmployeeDocument.Deactivate"/>) yeganə yol.
/// </para>
/// <para>
/// <b><see cref="EmployeeDocument.DocType"/> yaradılışdan sonra dəyişmir:</b> növ sətrin
/// identitidir. Yeni növ lazımdırsa, YENİ sətir yaradılır.
/// </para>
/// </summary>
public sealed class EmployeeDocumentsUseCase
{
    private readonly IEmployeeDocumentRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public EmployeeDocumentsUseCase(
        IEmployeeDocumentRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<EmployeeDocument> AddAsync(
        Guid tenantId, Employee actor, Guid employeeId,
        string docType, string? docNumber, string? fileRef,
        DateOnly? expiryDate, bool isBlocking,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Untrusted clock — sənəd əlavə edilə bilməz.");
        Require(actor, now);

        var doc = new EmployeeDocument(
            documentId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            docType: docType,
            docNumber: docNumber,
            fileRef: fileRef,
            expiryDate: expiryDate,
            isBlocking: isBlocking,
            uploadedBy: actor.Id,
            createdAt: now,
            updatedAt: now);

        await _repo.SaveAsync(TenantScope.Create(tenantId), doc, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(doc.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee_document.added", actor.Id, auditScope, ct).ConfigureAwait(false);
        return doc;
    }

    public async Task<EmployeeDocument> UpdateAsync(
        Guid tenantId, Employee actor, Guid documentId,
        string? docNumber, DateOnly? expiryDate, bool isBlocking,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);

        var scope = TenantScope.Create(tenantId);
        var doc = await _repo.GetByIdAsync(scope, documentId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sənəd tapılmadı.");

        doc.Update(docNumber, expiryDate, isBlocking, now);
        await _repo.SaveAsync(scope, doc, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee_document.updated", actor.Id, scope, ct).ConfigureAwait(false);
        return doc;
    }

    public async Task<EmployeeDocument> AttachFileAsync(
        Guid tenantId, Employee actor, Guid documentId, string fileRef,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);

        var scope = TenantScope.Create(tenantId);
        var doc = await _repo.GetByIdAsync(scope, documentId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sənəd tapılmadı.");

        doc.AttachFile(fileRef, now);
        await _repo.SaveAsync(scope, doc, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee_document.file_attached", actor.Id, scope, ct).ConfigureAwait(false);
        return doc;
    }

    public async Task DeactivateAsync(
        Guid tenantId, Employee actor, Guid documentId, string reason,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);

        var scope = TenantScope.Create(tenantId);
        var doc = await _repo.GetByIdAsync(scope, documentId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sənəd tapılmadı.");

        doc.Deactivate(reason, actor.Id, now);
        await _repo.SaveAsync(scope, doc, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee_document.deactivated", actor.Id, scope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Planlaşdırılmış işdir — aktor YOXDUR (<c>job_runner</c> başladır). Səlahiyyət yoxlaması aparılmır.
    /// Xəbərdarlıq eşiyi <paramref name="warningDays"/>-də (fallback <see cref="DocumentRuleEvaluator.DefaultExpiryWarningDays"/>).
    /// </summary>
    public async Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(
        Guid tenantId, int warningDays = 14, CancellationToken ct = default)
    {
        // Fail-open: unauthenticated / pre-login halında tenant boş ola bilər —
        // TenantScope.Create bunu SEC-008 pozuntusu kimi qəbul edir. Ekran açılıb
        // "rol siyahısı yüklənmədi" göstərməkdənsə boş nəticə qaytarırıq.
        if (tenantId == Guid.Empty) return System.Array.Empty<EmployeeDocument>();

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return System.Array.Empty<EmployeeDocument>();

        var asOf = DateOnly.FromDateTime(now.UtcDateTime);
        return await _repo.ListExpiringAsync(TenantScope.Create(tenantId), asOf, warningDays, ct).ConfigureAwait(false);
    }

    private static void Require(Employee actor, DateTimeOffset now)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        // Sənəd əlavəsi HR/Admin işidir — «can_manage_employees» sahibləri işçi məlumatına yaza bilir.
        if (!actor.HasPermission(Permission.CanManageEmployees, now))
            throw new UnauthorizedAccessException("«can_manage_employees» səlahiyyəti yoxdur.");
    }
}
