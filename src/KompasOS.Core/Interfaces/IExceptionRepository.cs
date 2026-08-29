using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Exceptions;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC Faza 3 — <see cref="ExceptionRecord"/> Vahid İstisna Motoru repository portu.</summary>
public interface IExceptionRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ExceptionRecord?> GetByIdAsync(Guid tenantId, Guid exceptionId, CancellationToken ct = default);

    /// <summary>Dedupe açarı ilə mövcud sətri tapır (planlaşdırılmış aşkarlama hər gecə eyni tapıntıyı görəcək).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ExceptionRecord?> FindByDedupeKeyAsync(
        Guid tenantId, string source, string dedupeKey, CancellationToken ct = default);

    /// <summary>Açıq istisnaların gələnlər qutusu (min severity filtri ilə).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<ExceptionRecord>> ListOpenAsync(
        Guid tenantId, ExceptionSeverity minSeverity, int pageSize,
        CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(ExceptionRecord record, CancellationToken ct = default);
}
