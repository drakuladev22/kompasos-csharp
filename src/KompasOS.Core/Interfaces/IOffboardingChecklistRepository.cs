using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Offboarding;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC v2 Faza 3.4 — <see cref="EmployeeOffboardingChecklist"/> repository portu.</summary>
public interface IOffboardingChecklistRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeOffboardingChecklist?> GetByIdAsync(Guid tenantId, Guid checklistId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeOffboardingChecklist?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(EmployeeOffboardingChecklist checklist, CancellationToken ct = default);

    /// <summary>
    /// #26 — HR ekranının siyahısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> portda YALNIZ tək sətir oxuyan metodlar vardı, yəni «hansı işçilərin
    /// offboarding-i açıqdır?» sualının cavabı heç bir yerdən görünmürdü. Avadanlıq geri
    /// alınmadan bağlanan proses real itki deməkdir.
    /// </para>
    ///
    /// <para>
    /// <b>Bəndlər qaytarılmır</b> — yalnız sayğaclar. Siyahıda bənd mətnləri göstərilmir və
    /// hər checklist üçün ayrıca sorğu ekranı yavaşladardı; bəndlər
    /// <see cref="GetByIdAsync"/> ilə gəlir.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<OffboardingSummary>> ListOpenAsync(
        Guid tenantId, bool includeCompleted = false, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bu anbar offboarding siyahısını dəstəkləmir — " +
            "`IOffboardingChecklistRepository.ListOpenAsync` implementasiya olunmayıb.");
}

/// <summary>
/// Siyahı sətri — bəndlərin ÖZÜ yox, SAYĞACLARI.
/// </summary>
/// <param name="OpenBlockingItems">
/// Cavablanmamış və ya «keçmədi» olan BLOKLAYICI bəndlərin sayı. Sıfır olmayan checklist
/// tamamlana bilməz — ekranın ən vacib sütunu budur.
/// </param>
public sealed record OffboardingSummary(
    Guid ChecklistId,
    Guid EmployeeId,
    OffboardingStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    int TotalItems,
    int UnansweredItems,
    int OpenBlockingItems);
