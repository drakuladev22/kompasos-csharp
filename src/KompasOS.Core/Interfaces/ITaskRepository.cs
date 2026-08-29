using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 6 — <see cref="TaskItem"/> repository portu.</summary>
public interface ITaskRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<TaskItem?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default);

    /// <summary>Vaxtı keçmiş amma hələ eskalasiya olmamış outstanding tapşırıqlar (planlayıcı üçün).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<TaskItem>> ListOverdueUnescalatedAsync(
        Guid tenantId, DateTimeOffset now, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(TaskItem task, CancellationToken ct = default);
}
