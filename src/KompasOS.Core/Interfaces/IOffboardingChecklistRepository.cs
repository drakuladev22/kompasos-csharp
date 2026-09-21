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

    /// <summary>
    /// İŞDƏN ÇIXIB, LAKİN PROSESİ BAŞLAMAYIB — HR-ın əsl iş siyahısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı.</b> Ekranın «işçi seç» siyahısı AKTİV işçilərdən qurulurdu
    /// (<c>IEmployeeDirectory.ListActiveAsync</c>). Halbuki checklist tərifə görə
    /// deaktivasiyadan SONRA yaradılır — yəni siyahıda hələ işləyən adamlar vardı,
    /// həqiqətən çıxmış adam isə YOX idi. Proses özü-özünü inkar edirdi: yalnız hələ
    /// getməmiş adam üçün «işdən çıxma» başlatmaq olurdu.
    /// </para>
    ///
    /// <para>
    /// İndi siyahı deaktiv edilmiş və hələ checklist-i olmayan işçilərdir. Bu, HR üçün
    /// eyni zamanda NƏZARƏT siyahısıdır: burada qalan ad «avadanlığı geri alınmamış,
    /// hesablaşması bağlanmamış adam» deməkdir.
    /// </para>
    ///
    /// <para>
    /// <b>Boş siyahı QAYTARILMIR</b> (defolt istisna atır): dəstəklənməyən anbarda boş
    /// nəticə «hamısının prosesi başlayıb» kimi oxunardı — yəni sükutla yanlış rahatlıq.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<OffboardingCandidate>> ListAwaitingOffboardingAsync(
        Guid tenantId, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bu anbar «prosesi başlamamış çıxmış işçilər» siyahısını dəstəkləmir — " +
            "`IOffboardingChecklistRepository.ListAwaitingOffboardingAsync` implementasiya olunmayıb.");
}

/// <summary>
/// Siyahı sətri — bəndlərin ÖZÜ yox, SAYĞACLARI.
/// </summary>
/// <param name="OpenBlockingItems">
/// Cavablanmamış və ya «keçmədi» olan BLOKLAYICI bəndlərin sayı. Sıfır olmayan checklist
/// tamamlana bilməz — ekranın ən vacib sütunu budur.
/// </param>
/// <param name="EmployeeName">
/// İşçinin adı — SORĞUDA həll olunur.
///
/// <para>
/// <b>Niyə burada, ekranda yox:</b> ekran adı <c>ListActiveAsync</c>-dən götürürdü, offboarding
/// isə DEAKTİV işçinin prosesidir. Nəticədə siyahıda məhz həmin adamların adı həmişə «—»
/// görünürdü — yəni sütun elə hallarda boş qalırdı ki, onların hamısı üçün lazım idi.
/// <c>employees</c> ilə <c>LEFT JOIN</c> <c>is_active</c>-ə baxmır.
/// </para>
/// </param>
public sealed record OffboardingSummary(
    Guid ChecklistId,
    Guid EmployeeId,
    string EmployeeName,
    OffboardingStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    int TotalItems,
    int UnansweredItems,
    int OpenBlockingItems);

/// <summary>
/// İşdən çıxmış, lakin offboarding prosesi hələ başlamamış işçi.
/// </summary>
/// <param name="DeactivatedAt">
/// Deaktivasiya anı — siyahı buna görə sıralanır (ən çox gözləyən ən yuxarıda).
/// <c>null</c> ola bilər: köhnə sətirlərdə sütun doldurulmayıb.
/// </param>
public sealed record OffboardingCandidate(
    Guid EmployeeId,
    string FullName,
    DateTimeOffset? DeactivatedAt);
