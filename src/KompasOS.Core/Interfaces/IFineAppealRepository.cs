using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// K-18 — <see cref="FineAppeal"/> aqreqatının repository portu (<c>kompasos.fine_appeals</c>).
///
/// <para>
/// <b>Niyə bu port indiyə qədər yox idi:</b> <see cref="FineAppeal"/> domendə tam yazılmışdı,
/// lakin onu saxlayan/oxuyan heç nə yox idi — nəticədə <see cref="Fine.MarkAppealOpened"/>
/// SIFIR dəfə çağırılırdı və <see cref="Fine.IsExportable"/>-in «qərarsız etirazı yoxdur»
/// şərti (M-6) ÖLÜ KOD idi. İşçi etiraz edə bilmədən cərimə 72-ci saatda avtomatik ixraca
/// düşürdü.
/// </para>
///
/// <para>
/// <b><c>fine_appeals.fine_id</c> UNIQUE-dir</b> (canlı sxem):
/// bir cəriməyə YALNIZ BİR etiraz sətri düşür. Ona görə port «siyahı» deyil,
/// <see cref="GetByFineAsync"/> ilə TƏK sətir qaytarır — ikinci etiraz cəhdi DB
/// səviyyəsində də rədd olunur, yəni use case-in yoxlaması ilə sxem eyni şeyi deyir.
/// </para>
///
/// <para>
/// <b>Defolt implementasiyalar QƏSDƏN <see cref="NotSupportedException"/> atır, boş nəticə
/// QAYTARMIR:</b> boş siyahı fail-silent olardı — HR növbəni «boş» görər, işçinin etirazı
/// isə cavabsız qalıb 72-ci saatda pul kəsintisinə çevrilərdi. Naxış
/// <see cref="IFineRepository.ListVisibleForEmployeeAsync"/> ilə eynidir.
/// </para>
/// </summary>
public interface IFineAppealRepository
{
    /// <summary>Bir cərimənin etirazı (yoxdursa <c>null</c>).</summary>
    Task<FineAppeal?> GetByFineAsync(
        TenantScope tenantScope, Guid fineId, CancellationToken ct = default)
        => throw new NotSupportedException(Unsupported(nameof(GetByFineAsync)));

    /// <summary>Etirazı id-yə görə oxuyur — HR növbəsindəki sətrin qərar axını üçün.</summary>
    Task<FineAppeal?> GetByIdAsync(
        TenantScope tenantScope, Guid appealId, CancellationToken ct = default)
        => throw new NotSupportedException(Unsupported(nameof(GetByIdAsync)));

    /// <summary>
    /// HR-ın baxış növbəsi — <c>PENDING</c> VƏ <c>EXPIRED</c> sətirlər BİRLİKDƏ.
    /// <para>
    /// <c>EXPIRED</c> daxildir, çünki (M-6) müddətin bitməsi «rədd» demək deyil: 72 saat
    /// işçinin GÖNDƏRMƏ hüququdur, HR-ın cavab vermə borcunun müddəti deyil. Onları
    /// gizlətmək cəriməni əbədi ixrac kilidində saxlayardı.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<FineAppeal>> ListUndecidedAsync(
        TenantScope tenantScope, CancellationToken ct = default)
        => throw new NotSupportedException(Unsupported(nameof(ListUndecidedAsync)));

    /// <summary>İşçinin öz etirazları — kiosk «Cərimələrim» kartı üçün.</summary>
    Task<IReadOnlyList<FineAppeal>> ListForEmployeeAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
        => throw new NotSupportedException(Unsupported(nameof(ListForEmployeeAsync)));

    /// <summary>Etirazı yazır və ya qərarını yeniləyir (<c>INSERT … ON CONFLICT (id) DO UPDATE</c>).</summary>
    Task SaveAsync(TenantScope tenantScope, FineAppeal appeal, CancellationToken ct = default)
        => throw new NotSupportedException(Unsupported(nameof(SaveAsync)));

    private static string Unsupported(string member) =>
        $"«IFineAppealRepository.{member}» portu bu adapterdə implement edilməyib — cərimə etirazı " +
        "axını işləmir. Boş nəticə QAYTARILMIR: mövcud etirazı «yoxdur» kimi göstərmək işçinin " +
        "72 saatlıq etiraz hüququnu sükutla silərdi (M-6).";
}
