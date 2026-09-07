using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.FieldReports;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC Faza 3 — <see cref="FieldReport"/> repository portu.</summary>
public interface IFieldReportRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<FieldReport?> GetByIdAsync(Guid tenantId, Guid reportId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(FieldReport report, CancellationToken ct = default);

    /// <summary>
    /// #61 — sahə hesabatı ekranının siyahısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> portda YALNIZ tək sətir oxuyan metod vardı, yəni təqdim edilmiş
    /// hesabatı görməyin heç bir yolu yox idi. İnsident bildirişi görünmürsə, o, bildirilməmiş
    /// sayılır.
    /// </para>
    ///
    /// <para>
    /// <b>Checklist bəndləri qaytarılmır</b> — siyahı ekranında onlar göstərilmir və hər
    /// hesabat üçün ayrıca sorğu audit hesabatları çoxalanda ekranı yavaşladardı. Bəndlər
    /// <see cref="GetByIdAsync"/> ilə gəlir.
    /// </para>
    /// </summary>
    /// <param name="openOnly">
    /// <c>true</c> → yalnız <c>SUBMITTED</c> və <c>IN_PROGRESS</c>. Bağlanmış hesabatlar
    /// tarixçədir və açıq işi siyahının dibinə itələyərdi.
    /// </param>
    Task<IReadOnlyList<FieldReport>> ListAsync(
        Guid tenantId, Guid? storeId = null, bool openOnly = true, int limit = 200,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bu anbar sahə hesabatı siyahısını dəstəkləmir — " +
            "`IFieldReportRepository.ListAsync` implementasiya olunmayıb.");
}
