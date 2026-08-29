using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4 — üç kataloqun idarəetməsi (Python <c>catalog_management.py</c> köçürməsi).
/// <para>
/// <b>ÜÇ AYRI SƏLAHİYYƏT:</b> <see cref="Permission.CanManageWorkModes"/>,
/// <see cref="Permission.CanManageFineTypes"/>, <see cref="Permission.CanManageLeaveTypes"/>.
/// Ayrı olması təsadüfi deyil: İcazə Növləri HR-ın gündəlik işidir; Cərimə Növləri isə PUL
/// təyin edir və HR-a defolt VERİLMİR — anti-fraud sövdələşməsinin qarşısını alır.
/// </para>
/// <para>
/// <b>NİYƏ DELETE YOX, DEACTIVATE:</b> silinmiş fine_type keçmiş cərimənin səbəbini
/// «naməlum»a çevirərdi (bax <see cref="WorkMode"/>/<see cref="FineTypeCatalogItem"/> başlığı).
/// </para>
/// </summary>
public sealed class CatalogManagementUseCase
{
    private readonly ICatalogRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;

    public CatalogManagementUseCase(ICatalogRepository repo, IPermissionService permissions, IAuditLog audit)
    {
        _repo = repo; _permissions = permissions; _audit = audit;
    }

    // ─────────────────────────── WORK MODE ─────────────────────────── //

    public async Task<WorkMode> SaveWorkModeAsync(Guid actorId, WorkMode entry, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(entry.TenantId);
        await RequireAsync(scope, actorId, Permission.CanManageWorkModes, "catalog.work_mode.save", ct).ConfigureAwait(false);
        await _repo.SaveWorkModeAsync(scope, entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"catalog.work_mode.saved:{entry.Id}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return entry;
    }

    public async Task DeactivateWorkModeAsync(Guid actorId, Guid workModeId, CancellationToken ct = default)
    {
        var entry = await _repo.GetWorkModeAsync(TenantScope.Root, workModeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"İş rejimi tapılmadı: {workModeId}");
        var scope = TenantScope.Create(entry.TenantId);
        await RequireAsync(scope, actorId, Permission.CanManageWorkModes, "catalog.work_mode.deactivate", ct).ConfigureAwait(false);
        entry.Deactivate();
        await _repo.SaveWorkModeAsync(scope, entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"catalog.work_mode.deactivated:{workModeId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
    }

    /// <summary>Növbə matrisi üçün — yalnız aktivlər, səlahiyyət tələb olunmur (seçir, dəyişmir).</summary>
    public Task<IReadOnlyList<WorkMode>> ListWorkModesForSelectionAsync(Guid tenantId, CancellationToken ct = default) =>
        _repo.ListWorkModesAsync(TenantScope.Create(tenantId), includeInactive: false, ct);

    public async Task<IReadOnlyList<WorkMode>> ListWorkModesForManagementAsync(Guid actorId, Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, Permission.CanManageWorkModes, "catalog.work_mode.list", ct).ConfigureAwait(false);
        return await _repo.ListWorkModesAsync(scope, includeInactive: true, ct).ConfigureAwait(false);
    }

    // ─────────────────────────── FINE TYPE ─────────────────────────── //

    public async Task<FineTypeCatalogItem> SaveFineTypeAsync(Guid actorId, FineTypeCatalogItem entry, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(entry.TenantId);
        await RequireAsync(scope, actorId, Permission.CanManageFineTypes, "catalog.fine_type.save", ct).ConfigureAwait(false);
        await _repo.SaveFineTypeAsync(scope, entry, ct).ConfigureAwait(false);
        // Qiymət dəyişikliyi keçmiş cərimələri ETKİLƏMİR, LAKİN GƏLƏCƏK cərimələrin məbləğini
        // təyin edir — auditdə kim/nə vaxt/nəyə qaldırdığı görünməlidir (anti-fraud).
        await _audit.WriteAsync($"catalog.fine_type.saved:{entry.Id}:{entry.StandardAmount.ToDbString()}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return entry;
    }

    public async Task DeactivateFineTypeAsync(Guid actorId, Guid fineTypeId, CancellationToken ct = default)
    {
        var entry = await _repo.GetFineTypeAsync(TenantScope.Root, fineTypeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Cərimə növü tapılmadı: {fineTypeId}");
        var scope = TenantScope.Create(entry.TenantId);
        await RequireAsync(scope, actorId, Permission.CanManageFineTypes, "catalog.fine_type.deactivate", ct).ConfigureAwait(false);
        entry.Deactivate();
        await _repo.SaveFineTypeAsync(scope, entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"catalog.fine_type.deactivated:{fineTypeId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
    }

    /// <summary>Kamera Operatorunun cərimə ekranındakı açılan siyahı — səlahiyyət yoxlanmır
    /// (operator qiyməti təyin edən deyil, seçəndir; yoxlama olsaydı ekran boş qalardı).</summary>
    public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesForSelectionAsync(Guid tenantId, CancellationToken ct = default) =>
        _repo.ListFineTypesAsync(TenantScope.Create(tenantId), includeInactive: false, ct);

    public async Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesForManagementAsync(Guid actorId, Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, Permission.CanManageFineTypes, "catalog.fine_type.list", ct).ConfigureAwait(false);
        return await _repo.ListFineTypesAsync(scope, includeInactive: true, ct).ConfigureAwait(false);
    }

    // ─────────────────────────── LEAVE TYPE ─────────────────────────── //

    public async Task<LeaveTypeCatalogItem> SaveLeaveTypeAsync(Guid actorId, LeaveTypeCatalogItem entry, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(entry.TenantId);
        await RequireAsync(scope, actorId, Permission.CanManageLeaveTypes, "catalog.leave_type.save", ct).ConfigureAwait(false);
        await _repo.SaveLeaveTypeAsync(scope, entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"catalog.leave_type.saved:{entry.Id}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return entry;
    }

    public async Task DeactivateLeaveTypeAsync(Guid actorId, Guid leaveTypeId, CancellationToken ct = default)
    {
        var entry = await _repo.GetLeaveTypeAsync(TenantScope.Root, leaveTypeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"İcazə növü tapılmadı: {leaveTypeId}");
        var scope = TenantScope.Create(entry.TenantId);
        await RequireAsync(scope, actorId, Permission.CanManageLeaveTypes, "catalog.leave_type.deactivate", ct).ConfigureAwait(false);
        entry.Deactivate();
        await _repo.SaveLeaveTypeAsync(scope, entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"catalog.leave_type.deactivated:{leaveTypeId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesForSelectionAsync(Guid tenantId, CancellationToken ct = default) =>
        _repo.ListLeaveTypesAsync(TenantScope.Create(tenantId), includeInactive: false, ct);

    public async Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesForManagementAsync(Guid actorId, Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, Permission.CanManageLeaveTypes, "catalog.leave_type.list", ct).ConfigureAwait(false);
        return await _repo.ListLeaveTypesAsync(scope, includeInactive: true, ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, Permission perm, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, perm, ct).ConfigureAwait(false)) return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException($"«{perm}» səlahiyyəti yoxdur.");
    }
}

/// <summary>Üç kataloq üçün oxu/yazı portu.
/// <remarks>
/// <b>Wave 10 Batch B:</b> köhnə <c>Guid tenantId</c> imzaları [Obsolete] — TenantScope
/// overload-una keç. Get-lərə də scope əlavə olundu ki, eyni id müxtəlif tenant-lərdə
/// olsa cross-tenant leakage baş verməsin (SEC-008 icrası).
/// </remarks>
/// </summary>
public interface ICatalogRepository
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default);
    Task<WorkMode?> GetWorkModeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetWorkModeAsync(id, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default);
    Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListWorkModesAsync(tenantScope?.TenantId ?? Guid.Empty, includeInactive, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default);
    Task SaveWorkModeAsync(TenantScope tenantScope, WorkMode entry, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveWorkModeAsync(entry, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default);
    Task<FineTypeCatalogItem?> GetFineTypeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetFineTypeAsync(id, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default);
    Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListFineTypesAsync(tenantScope?.TenantId ?? Guid.Empty, includeInactive, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default);
    Task SaveFineTypeAsync(TenantScope tenantScope, FineTypeCatalogItem entry, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveFineTypeAsync(entry, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default);
    Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetLeaveTypeAsync(id, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default);
    Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListLeaveTypesAsync(tenantScope?.TenantId ?? Guid.Empty, includeInactive, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default);
    Task SaveLeaveTypeAsync(TenantScope tenantScope, LeaveTypeCatalogItem entry, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveLeaveTypeAsync(entry, ct);
#pragma warning restore CS0618
    }
}
