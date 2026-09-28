using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.AnnualLeave;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 4 — <see cref="AnnualLeaveRequest"/> repository portu.
/// <para>
/// <b>Balans ayrıca yol</b> (<see cref="ConsumeBalanceAsync"/>): şərti UPDATE + rowcount ilə
/// yarış həll olunur — iki paralel təsdiq eyni balansı «kifayətdir» deyə bilməsin
/// (Python-dakı <c>open_shift_repository.claim</c> naxışı).
/// </para>
/// </summary>
public interface IAnnualLeaveRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AnnualLeaveRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);

    /// <summary>İşçinin verilmiş tarix aralığında ÜST-ÜSTƏ DÜŞƏN təsdiqlənmiş məzuniyyəti varmı.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate, CancellationToken ct = default);

    /// <summary>
    /// İşçinin verilmiş aralıqla ÜST-ÜSTƏ DÜŞƏN, hələ QƏRAR GÖZLƏYƏN sorğusu varmı.
    ///
    /// <para>
    /// <b>Niyə (canlı QA, 2026-09-28, qa.satici):</b> yalnız təsdiqlənmişlə kəsişmə yoxlanırdı.
    /// İşçi eyni tarixləri ikinci dəfə göndərdi və ikisi də qəbul olundu — HR növbəsində iki
    /// eyni sorğu, «Şəxsi kabinet»də isə birincinin izi belə yox idi (təkrarın səbəbi budur).
    /// </para>
    ///
    /// <para>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — <c>null</c> qaytarmaq
    /// portu implement etməyən adapteri «gözləyən sorğu yoxdur» kimi göstərərdi (fail-silent).
    /// </para>
    /// </summary>
    Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.FindOverlappingPendingAsync` portunu implement etmir — " +
            "eyni tarixlərə təkrar sorğunun qarşısı alına bilmir.");

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(AnnualLeaveRequest request, CancellationToken ct = default);

    /// <summary>
    /// Sorğunu QƏRARLI vəziyyətə keçirir — <b>şərti</b> UPDATE (<c>status = @expected</c>).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> qərar yolu «oxu → yaddaşda <c>EnsureDecidable</c> → balansı sil →
    /// <c>SaveAsync</c>» ardıcıllığı idi. <c>SaveAsync</c> isə şərtsiz upsert-dir
    /// (<c>ON CONFLICT (id) DO UPDATE</c>), yəni iki paralel təsdiq eyni sorğunu iki dəfə
    /// «PendingApproval» görüb HƏR İKİSİ balansdan gün silirdi — sonra ikisi də statusu
    /// yazırdı və heç bir səhv görünmürdü. Balansın öz şərti UPDATE-i yalnız «mənfiyə
    /// düşməsin»i qoruyur, «eyni sorğu iki dəfə»ni yox.
    /// </para>
    /// <para>
    /// <b>Niyə ayrı metod:</b> <see cref="SaveAsync"/> həm də sorğunun YARADILMASINDA və
    /// erkən qayıdışda işlənir — ona status predikatı qoysaydıq həmin yollar sınardı.
    /// </para>
    /// </summary>
    /// <returns>
    /// <c>true</c> — keçid BU çağırışda baş verdi. <c>false</c> — sətir artıq
    /// <paramref name="expectedPreviousStatus"/> vəziyyətində DEYİL (kimsə qabaqladı);
    /// çağıran balansı geri qaytarmalıdır.
    /// </returns>
    /// <remarks>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — <c>true</c> qaytarmaq
    /// portu implement etməyən adapteri «yarış yoxdur» kimi göstərərdi (fail-silent).
    /// </remarks>
    Task<bool> TryMarkDecidedAsync(
        Guid tenantId, AnnualLeaveRequest request,
        Domain.AnnualLeave.AnnualLeaveStatus expectedPreviousStatus,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            "TryMarkDecidedAsync bu adapterdə dəstəklənmir — şərti keçid olmadan paralel qərar balansı iki dəfə silər.");

    /// <summary>Balansdan gün çıxarır — şərti UPDATE ilə yarış həll olunur.
    /// Balans kifayət etmirsə <c>false</c> qaytarır (sətir dəyişmir).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> ConsumeBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);

    /// <summary>Balansa gün qaytarır (ləğv / erkən qayıdış).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task RestoreBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);

    /// <summary>
    /// SPEC <c>expire_carryover</c> — «İSTİFADƏ ET YA İTİR» son tarixindən sonra qalan
    /// köçürməni SİLİR (tenant üzrə toplu, şərti UPDATE).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> C#-da bu əməliyyat ÜMUMİYYƏTLƏ yox idi. <c>CarryoverStillUsable</c>
    /// yalnız GÖSTƏRİM üçün hesablanırdı; balans sətri isə köçürməni əbədi saxlayırdı və
    /// növbəti il provisioning-i onu YENİDƏN köçürürdü. Yəni son tarix heç bir günü
    /// yandırmırdı — qayda sənəddə var idi, kodda yox.
    /// </para>
    /// <para>
    /// <b>İdempotentdir:</b> ikinci icra 0 sətir toxunur. İstifadə EDİLMİŞ köçürmə hissəsi
    /// qorunur (<c>LEAST(carried_over_days, GREATEST(0, used_days))</c>) — əks halda
    /// artıq götürülmüş məzuniyyət «icazəsiz» kimi mənfi balans yaradardı.
    /// </para>
    /// </summary>
    /// <returns>Köçürməsi kəsilən sətir sayı.</returns>
    /// <remarks>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — 0 qaytarmaq portu
    /// implement etməyən adapteri «yandırılası gün yox idi» kimi göstərərdi (fail-silent).
    /// </remarks>
    Task<int> ExpireCarryoverAsync(Guid tenantId, int year, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "ExpireCarryoverAsync bu adapterdə dəstəklənmir — köçürmə yandırılmasa balans ildən-ilə şişər.");

    /// <summary>
    /// Balans sətrini OXUYUR (kiosk «İllik məzuniyyət» kartı, HR ekranları). Yazı yolu
    /// <see cref="ConsumeBalanceAsync"/>-dədir — bu metod heç nə dəyişmir.
    /// </summary>
    /// <returns>
    /// <c>null</c> — balans sətri YOXDUR, yəni HR bu işçi/il üçün hüquq hələ yazmayıb.
    /// Bu, «0 gün» DEYİL və çağıran tərəf onları qarışdırmamalıdır: «0 gün qalıb» işçiyə
    /// məzuniyyətini yandırdığını deyər, halbuki sətir sadəcə açılmayıb.
    /// </returns>
    /// <remarks>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — <c>null</c> qaytarmaq
    /// portu implement etməyən adapteri «balans yoxdur» kimi göstərərdi (fail-silent).
    /// Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.
    /// </remarks>
    /// <summary>
    /// FAZA 6 — BALANS SƏTRİNİ AÇIR (il dönümü / yeni işçi provisioning-i).
    ///
    /// <para>
    /// <b>İDEMPOTENT və ÜSTÜNDƏN YAZMIR</b> (<c>ON CONFLICT DO NOTHING</c>):
    /// <list type="bullet">
    ///   <item>təkrar içra köçürməni İKİ DƏFƏ əlavə etməməlidir;</item>
    ///   <item>HR sətri əl ilə düzəldibsə, avtomatik proses onun düzəlişini SİLMƏMƏLİDİR.</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <returns><c>true</c> — sətir YENİ yaradıldı; <c>false</c> — artıq vardı (toxunulmadı).</returns>
    Task<bool> ProvisionBalanceAsync(
        Guid tenantId, Guid employeeId, int year,
        decimal entitledDays, decimal carriedOverDays, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.ProvisionBalanceAsync` portunu implement etmir — " +
            "illik balans sətri açıla bilmir. Sükutla «uğurlu» qaytarılmır: proses işi bitmiş sayar, " +
            "işçi isə hər təsdiqdə «balans çatmır» görərdi.");

    /// <summary>
    /// Verilmiş il üçün balans sətri OLMAYAN aktiv işçilər.
    /// <para>
    /// Süzgəc SQL-dədir: bütün heyəti yaddaşa çəkib sonra süzmək min işçili şəbəkədə
    /// hər gün mənasız yük olardı.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<(Guid EmployeeId, DateOnly? HireDate)>> ListEmployeesMissingBalanceAsync(
        Guid tenantId, int year, int limit = 500, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.ListEmployeesMissingBalanceAsync` portunu " +
            "implement etmir — balans sətri olmayan işçilər tapıla bilmir. Boş siyahı QAYTARILMIR: " +
            "o, «hamısının sətri var» kimi oxunardı.");

    /// <summary>
    /// FAZA 6 / Y-28 — TƏSDİQ GÖZLƏYƏN sorğular (HR təsdiq ekranı).
    ///
    /// <para>
    /// <b>Niyə ayrıca metod, bütün sorğuları oxuyub süzmək deyil:</b> gözləyən sorğular
    /// ilə həll edilmişlər arasındakı nisbət vaxt keçdikcə 100:1 olur — süzgəc UI-da olsaydı
    /// ekran illik arşivi çəkib sonra 99%-ni atardı.
    /// </para>
    ///
    /// <para>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — boş siyahı HR-ə
    /// «təsdiq gözləyən yoxdur» deyib işçinin sorğusunu GÖRÜNMƏZ edərdi.
    /// </para>
    /// </summary>
    /// <param name="limit">Bir səhifədə maksimum sətir — sərhədsiz sorğu UI-ı dondura bilər.</param>
    Task<IReadOnlyList<AnnualLeaveRequest>> ListPendingAsync(
        Guid tenantId, int limit = 200, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.ListPendingAsync` portunu implement etmir — " +
            "təsdiq gözləyən illik məzuniyyət sorğuları oxuna bilmir. Boş siyahı QAYTARILMIR: " +
            "o, «təsdiq gözləyən yoxdur» kimi oxunardı.");

    Task<AnnualLeaveBalance?> GetBalanceAsync(
        Guid tenantId, Guid employeeId, int year, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.GetBalanceAsync` portunu implement etmir — " +
            "illik məzuniyyət balansı oxuna bilmir.");

    /// <summary>
    /// ÇOX İŞÇİNİN balansı BİR sorğuda — təsdiq ekranı üçün.
    ///
    /// <para>
    /// <b>Niyə var (QA ilə ölçüldü, 2026-09-22).</b> «İllik Məzuniyyət Təsdiqi» ekranı
    /// balansı sətir-sətir oxuyurdu. Supabase pooler-i SESSİYA rejimindədir
    /// (<c>pool_size = 15</c>, CLAUDE.md §7), yəni sətir sayı ilə artan sorğu axını
    /// yavaşlıqdan başqa, qonşu istifadəçidə <c>XX000 (EMAXCONNSESSION)</c> kimi də
    /// görünə bilir.
    /// </para>
    ///
    /// <para>
    /// <b>Default impl DÖNGÜ ilə tək-tək oxuyur, istisna ATMIR və boş siyahı da
    /// QAYTARMIR.</b> Səbəb: bu, davranış deyil, YALNIZ sorğu sayı optimallaşdırmasıdır —
    /// override etməyən adapter üçün nəticə eynidir, sadəcə sorğu sayı çoxdur. Boş siyahı
    /// qaytarsaydıq, batch-i implement etməyən adapterdə bütün balanslar «yoxdur»
    /// görünərdi və HR sıfır qalıqla təsdiq qərarı verərdi.
    /// </para>
    /// </summary>
    /// <param name="year">Balans ili — sorğunun BAŞLANĞIC ilinə görə seçilir.</param>
    async Task<IReadOnlyDictionary<Guid, AnnualLeaveBalance>> ListBalancesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> employeeIds, int year,
        CancellationToken ct = default)
    {
        var map = new Dictionary<Guid, AnnualLeaveBalance>();
        if (employeeIds is null) return map;

        foreach (var id in employeeIds)
        {
            var balance = await GetBalanceAsync(tenantId, id, year, ct).ConfigureAwait(false);
            if (balance is not null) map[id] = balance;
        }

        return map;
    }
}
