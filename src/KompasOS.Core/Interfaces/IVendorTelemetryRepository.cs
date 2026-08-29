using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Vendor;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 8 — Vendor DB üzərində aqreqasiya edilmiş telemetriyanın yazma/oxu portu.
/// <para>
/// <b>PII qadağa:</b> <see cref="VendorTelemetry"/> tipinin özü (bax konstruktor imzası) PII sahələri
/// qəbul etmir; bu port da yalnız həmin tipi qəbul edir — port səviyyəsində əlavə validasiya lazım deyil.
/// </para>
/// </summary>
public interface IVendorTelemetryRepository
{
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task WriteAsync(VendorTelemetry telemetry, CancellationToken ct = default);

    /// <summary>Master License Panel-də tenant sıraları üçün: son N pəncərənin aqreqatı.</summary>
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task<IReadOnlyList<VendorTelemetry>> QueryAsync(
        Guid tenantId, DateTimeOffset since, CancellationToken ct = default);

    /// <summary>
    /// Bütün tenant-lar üzərində birləşmiş sorğu — "Bütün tenant-lar" filtri üçün per-tenant N
    /// çağırışın əvəzinə tək SQL. Nəticə tenant üzrə qruplaşdırılmır; qruplaşdırma UI tərəfindədir.
    /// </summary>
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task<IReadOnlyList<VendorTelemetry>> QueryAllTenantsAsync(
        DateTimeOffset since, CancellationToken ct = default);
}
