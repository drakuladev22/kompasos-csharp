using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.ShiftHandoff;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 5.3 — <see cref="ShiftHandoffNote"/> repository portu
/// (<c>kompasos.shift_handoff_notes</c>, Python <c>ShiftHandoffRepository</c> köçürməsi).
/// <para>
/// <b>K-17 qalığı — YAZMA yolu əlavə olundu.</b> Əvvəl port yalnız oxuyurdu: işçi təhvil
/// qeydlərini GÖRÜRDÜ, lakin nə yeni qeyd yaza, nə də mövcud qeydi qəbul edə bilirdi
/// (Python <c>ShiftHandoffUseCase.leave_note</c>/<c>acknowledge</c> qarşılıqsız qalmışdı).
/// </para>
/// <para>
/// <b>Ümumi <c>SaveAsync</c> (upsert) QƏSDƏN YOXDUR.</b> Təhvil qeydi audit-kritik sətirdir:
/// «kim təhvil aldı» faktı bir dəfə yazılır. Bütün aqreqatı yenidən yazan upsert son yazanın
/// qalibi olduğu (last-write-wins) bir yol açardı və eyni anda iki terminaldan gələn qəbul
/// bir-birini sükutla üzərinə yazardı (CLAUDE.md — audit-kritik data LWW ilə həll edilmir).
/// Əvəzinə iki DAR metod var: <see cref="InsertAsync"/> (yalnız yeni sətir) və
/// <see cref="TryAcknowledgeAsync"/> (şərti UPDATE — yarışın həqiqi qapağı).
/// </para>
/// </summary>
public interface IShiftHandoffNoteRepository
{
    /// <summary>
    /// Mağazanın QƏBUL EDİLMƏMİŞ təhvil qeydləri, ən yenisi əvvəldə
    /// (<c>idx_handoff_unacknowledged</c> qismən indeksinin dəqiq forması).
    /// <para>
    /// <b>Görünmə pəncərəsi BURADA SÜZÜLMÜR</b> — o, Root parametridir
    /// (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>) və hər oxunuşda yenidən tətbiq olunmalıdır ki,
    /// hədd dəyişəndə köhnə qeydlər dərhal yeni qaydaya tabe olsun. Süzgəc
    /// <see cref="ShiftHandoffNote.IsVisibleAt"/> ilə çağıran tərəfdədir (Python ilə eyni
    /// bölgü). Eyni səbəbdən «öz qeydim deyil» şərti də burada YOXDUR: o, cari işçidən asılıdır.
    /// </para>
    /// <para>
    /// <b>Mağaza süzgəci MƏCBURİDİR:</b> təhvil qeydi mağazanın növbə sırasına aiddir —
    /// tenant miqyasında oxumaq başqa filialın kassa vəziyyətini sızdırardı.
    /// </para>
    /// </summary>
    /// <param name="limit">Tavan — pəncərə süzgəci yaddaşda tətbiq olunduğu üçün sorğu
    /// məhdudlaşdırılmalıdır. Sıfır/mənfi dəyər boş siyahı qaytarır.</param>
    Task<IReadOnlyList<ShiftHandoffNote>> ListOpenForStoreAsync(
        TenantScope tenantScope, Guid storeId, int limit, CancellationToken ct = default);

    /// <summary>
    /// Bir qeyd — <c>[Qəbul edirəm]</c> axınının ilk addımı.
    /// <para>
    /// Qəbul edilmiş qeydi də qaytarır (siyahı sorğusundan fərqli olaraq): «bu qeydi başqa
    /// işçi artıq qəbul edib» cavabı ilə «belə qeyd yoxdur» cavabı FƏRQLİ hallardır və
    /// ekranda fərqli oxunmalıdır.
    /// </para>
    /// </summary>
    Task<ShiftHandoffNote?> GetByIdAsync(
        TenantScope tenantScope, Guid noteId, CancellationToken ct = default);

    /// <summary>
    /// YENİ qeyd sətri. <b>Yalnız INSERT</b> — mövcud sətri yeniləmir (bax portun başlığı:
    /// qəbul faktının üzərinə yazılması qadağandır).
    /// </summary>
    Task InsertAsync(ShiftHandoffNote note, CancellationToken ct = default);

    /// <summary>
    /// Qəbul faktını yazır. <b>Şərti UPDATE</b>-dir və <c>true</c> yalnız sətir HƏQİQƏTƏN
    /// dəyişdikdə qayıdır.
    /// <para>
    /// <b>Niyə şərti:</b> kiosk PAYLAŞILAN terminaldır və eyni qeydi iki işçi eyni anda qəbul
    /// edə bilər. Oxu → aqreqat yoxlaması → yazma ardıcıllığında iki oxu arasında pəncərə var;
    /// şərtsiz UPDATE ikinci işçini birincinin üzərinə yazardı və «kim təhvil aldı» sualının
    /// cavabı SÜKUTLA dəyişərdi. Aqreqat yoxlaması (<see cref="ShiftHandoffNote.Acknowledge"/>)
    /// saxlanılır — o, defense-in-depth-dir, yarış qapağı isə budur
    /// (<c>IOpenShiftRepository.TryClaimAsync</c> ilə eyni naxış).
    /// </para>
    /// </summary>
    /// <returns><c>false</c> — sətir artıq qəbul edilib, tenant uyğun deyil, mövcud deyil və
    /// ya işçi qeydin ÖZ müəllifidir.</returns>
    Task<bool> TryAcknowledgeAsync(
        TenantScope tenantScope, Guid noteId, Guid employeeId, DateTimeOffset acknowledgedAt,
        CancellationToken ct = default);
}
