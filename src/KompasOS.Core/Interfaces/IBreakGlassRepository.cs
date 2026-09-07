using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.BreakGlass;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 5.4 — Fövqəladə giriş sətirlərinin repository portu.
/// <para>
/// <b>Trustee reyestri AYRICA yoxlanır:</b> sorğu vermək istəyən şəxsin trustee kimi
/// təyin edildiyini <see cref="FindActiveTrusteeAsync"/> qaytarır. Reyestrə əlavə etmək
/// <c>can_manage_break_glass</c> (yalnız Root) səlahiyyəti tələb edir.
/// </para>
/// </summary>
public interface IBreakGlassRepository
{
    /// <summary>İşçi bu tenant üçün aktiv ehtiyat-admin siyahısındadır?</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<BreakGlassTrustee?> FindActiveTrusteeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Aylıq tavan yoxlaması üçün: verilmiş ayda TƏSDİQLƏNMİŞ sayğac.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<int> CountApprovedGrantsInMonthAsync(Guid tenantId, Guid employeeId, int year, int month, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<BreakGlassGrant?> GetGrantAsync(Guid tenantId, Guid grantId, CancellationToken ct = default);

    /// <summary>Aktiv (approve olunmuş, vaxtı çatmamış) səlahiyyəti tap.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<BreakGlassGrant?> FindActiveGrantAsync(Guid tenantId, Guid employeeId, DateTimeOffset now, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveGrantAsync(BreakGlassGrant grant, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveTrusteeAsync(BreakGlassTrustee trustee, CancellationToken ct = default);

    /// <summary>
    /// #61 — Break-Glass ekranının siyahısı: bütün səlahiyyət sətirləri, ən yenisi əvvəldə.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> portda YALNIZ tək sətir oxuyan metodlar vardı, yəni «kim fövqəladə
    /// giriş istəyib?» sualının cavabı heç bir yerdən görünmürdü. Fövqəladə giriş
    /// təsdiq-pəncərəsi ilə məhdud olduğuna görə (adətən dəqiqələr) görünməyən sorğu
    /// PRAKTİKADA rədd edilmiş sorğudur.
    /// </para>
    ///
    /// <para>
    /// Defolt implementasiya AÇIQ istisna atır — boş siyahı «sorğu yoxdur» kimi oxunardı.
    /// </para>
    /// </summary>
    /// <param name="openOnly">
    /// <c>true</c> → yalnız <c>PENDING_APPROVAL</c> və <c>ACTIVE</c>. Bağlanmış sətirlər
    /// tarixçədir; təsdiqçinin ekranını doldurub təcili sorğunu gizlədərdi.
    /// </param>
    Task<IReadOnlyList<BreakGlassGrant>> ListGrantsAsync(
        Guid tenantId, bool openOnly = true, int limit = 100, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bu anbar Break-Glass siyahısını dəstəkləmir — `IBreakGlassRepository.ListGrantsAsync` " +
            "implementasiya olunmayıb.");

    /// <summary>Etibarlı şəxslər reyestri — ekranın «kim istəyə bilər» sütunu.</summary>
    Task<IReadOnlyList<BreakGlassTrustee>> ListTrusteesAsync(
        Guid tenantId, bool activeOnly = true, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bu anbar etibarlı şəxs siyahısını dəstəkləmir — " +
            "`IBreakGlassRepository.ListTrusteesAsync` implementasiya olunmayıb.");
}
