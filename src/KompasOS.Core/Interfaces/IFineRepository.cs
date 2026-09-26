using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <see cref="Fine"/> aqreqatı üçün repository portu.
/// <para>
/// <b>İdempotentlik:</b> yaradılış vaxtı bilinən <c>IdempotencyKey</c> ilə çağırışlar
/// eyni cərimə obyekti qaytarmalıdır (SPEC bölmə 4 D7 audit tapıntısı — ikiqat kəsintiyə
/// qarşı DB tərəfindəki qismən unikal indekslə birgə çıxış edir).
/// </para>
/// <remarks>
/// <b>Batch B refactor:</b> bütün metodlar <see cref="KompasOS.Core.Domain.Auth.TenantScope"/>
/// parametrini məcburi qəbul edəcək. <c>GetByIdAsync</c> hazırda "RLS-ə tabe deyil" qeydi
/// daşıyır — Batch B-də scope daxilində fail-closed guard-a keçir (SEC-008).
/// </remarks>
/// </summary>
public interface IFineRepository
{
    /// <summary>Cəriməni id-yə görə tap (yalnız daxili istifadə üçün — RLS-ə tabe deyil).</summary>
    /// <remarks>
    /// <b>Wave 7:</b> köhnə imza — cross-tenant sızma riski var (bax
    /// <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §2.2). Yeni çağırılar
    /// <see cref="GetByIdAsync(TenantScope, Guid, CancellationToken)"/>-a köçürülməlidir.
    /// </remarks>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu id-üzərindən oxu. SQL-də <c>WHERE f.id = @id AND f.tenant_id = @tenantId</c>
    /// (Root scope halında tenant filter atılır — vendor cross-tenant sorğu üçün).
    /// <para>
    /// <b>Default impl:</b> köhnə tenant-siz metoda düşür — test/in-memory adapter-ləri override
    /// etməyə məcbur DEYİL. Real Postgres adapter-i (<c>SupabaseFineRepository</c>) override edir.
    /// </para>
    /// </summary>
    Task<Fine?> GetByIdAsync(TenantScope tenantScope, Guid fineId, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetByIdAsync(fineId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Verilmiş idempotency açarı ilə əvvəllər yazılmış cəriməni tapır. Tapılmasa <c>null</c>.
    /// GUI forma açılışında bir açar yaradılır; hər klikdə <see cref="SaveAsync"/> əvəzinə
    /// use case əvvəlcə bunu çağıraraq təkrar-yaradılışı ayıra bilər.
    /// </summary>
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə <c>Guid tenantId</c> imzası [Obsolete] — yeni çağırılar
    /// <see cref="FindByIdempotencyKeyAsync(TenantScope, Guid, CancellationToken)"/>-a köçürülməlidir.
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu idempotentlik axtarışı. Root scope halında bütün tenant-lərdə axtarılır
    /// (vendor cross-tenant reconciliation) — istifadəsi audit izində Master aktoru ilə birgə görünür.
    /// </summary>
    Task<Fine?> FindByIdempotencyKeyAsync(TenantScope tenantScope, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return FindByIdempotencyKeyAsync(tenantScope?.TenantId ?? Guid.Empty, idempotencyKey, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>Aylıq İcmalda gözləyən cərimələr (PENDING_REVIEW).</summary>
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə <c>Guid tenantId</c> imzası [Obsolete] — yeni çağırılar TenantScope overload-una keç.
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu gözləyən cərimələr siyahısı. Root scope halında tenant süzgəci atılır
    /// (vendor cross-tenant icmal) — mağaza filter yenə qüvvədə qalır.
    /// </summary>
    Task<IReadOnlyList<Fine>> ListPendingReviewAsync(TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return ListPendingReviewAsync(tenantScope?.TenantId ?? Guid.Empty, storeId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Aktorun GÖRDÜYÜ BÜTÜN filiallarda icmal gözləyən cərimələr — «Cərimə İcmalı» və
    /// «Aylıq İcmal» ekranlarının mənbəyi.
    ///
    /// <para>
    /// <b>Niyə tək-filial sorğusu yetmir (canlı QA, 2026-09-26):</b> hər iki ekran
    /// <see cref="ListPendingReviewAsync(TenantScope, Guid, CancellationToken)"/>-u
    /// <c>Guid.Empty</c> filialı ilə çağırırdı — filial seçimi heç vaxt qurulmamışdı. Nəticə:
    /// kamera iki cərimə yazdı, icmal isə «gözləyən cərimə yoxdur» dedi; cərimə nəşr oluna,
    /// işçi onu görə, etiraz edə bilmədi. Səhv «məlumat yoxdur» kimi göründüyü üçün aylarla
    /// gözdən qaçdı.
    /// </para>
    ///
    /// <para>
    /// <b>Defolt implementasiya:</b> sayılı filial dəsti (<see cref="StoreScopeCategory.ForStores"/>,
    /// <see cref="StoreScopeCategory.SingleStore"/>) üçün hər filial ayrıca soruşulur.
    /// <see cref="StoreScopeCategory.AllStores"/> üçün isə filial siyahısı repozitoriyaya
    /// məlum deyil — adapter bunu tək sorğu ilə öz implementasiya etməlidir; etməyibsə
    /// AÇIQ <see cref="NotSupportedException"/> atılır. Boş siyahı qaytarmaq olmazdı: məhz
    /// həmin «sükutlu boşluq» bu qüsurun özü idi.
    /// </para>
    /// </summary>
    async Task<IReadOnlyList<Fine>> ListPendingReviewInScopeAsync(
        StoreScope storeScope, CancellationToken cancellationToken = default)
    {
        if (storeScope is null) throw new ArgumentNullException(nameof(storeScope));
        if (storeScope.Category == StoreScopeCategory.AllStores)
            throw new NotSupportedException(
                "Bu cərimə adapteri bütün filialların icmalını oxumağı dəstəkləmir.");

        var all = new List<Fine>();
        foreach (var storeId in storeScope.StoreIds)
            all.AddRange(await ListPendingReviewAsync(storeScope.Tenant, storeId, cancellationToken)
                .ConfigureAwait(false));
        return all;
    }

    /// <summary>
    /// İşçinin ÖZÜNƏ GÖRÜNƏN cərimələri — kiosk «Cərimələr» kartı və işçi profili üçün.
    /// <para>
    /// <b>NƏŞR OLUNMAMIŞ SƏTİRLƏR QAYTARILMIR</b> (<see cref="Fine.IsVisibleToEmployee"/>,
    /// <c>Fine.cs</c> «İKİ MƏRHƏLƏLİ GÖRÜNMƏ»): cərimə hələ Aylıq İcmaldadır, heç kim onu
    /// təsdiqləməyib. Onu işçiyə göstərmək «sənə cərimə yazıldı» demək olardı, halbuki icmal
    /// onu SİLƏ bilər — mövcud olmayan cərimə göstərmək ən pis səhvdir.
    /// </para>
    /// <para>
    /// <b>Məbləğ <see cref="Fine.Amount"/>-dur, <see cref="Fine.OriginalAmount"/> DEYİL</b> —
    /// azaldılmış (<c>REDUCED</c>) cərimə işçiyə AZALDILMIŞ məbləği göstərməlidir; ləğv
    /// edilmiş (<c>REVERSED</c>) cərimənin məbləği 0-dır. Sətir yenə qaytarılır, çünki işçi
    /// «etirazım qəbul olundu» nəticəsini görməlidir (dəyişməzlik qaydası: qeyd silinmir).
    /// </para>
    /// <para>
    /// <b>Mağaza süzgəci opsionaldır və defolt olaraq TƏTBİQ OLUNMUR:</b> cərimə İŞÇİYƏ
    /// bağlıdır (maaşından kəsilir), mağazaya yox — filial dəyişən işçi köhnə filialdakı
    /// cəriməsini görməkdə davam etməlidir. <c>storeId</c> yalnız mağaza-səviyyəli icmal
    /// ekranları üçün nəzərdə tutulub.
    /// </para>
    /// <para>
    /// <b>Default impl QƏSDƏN <see cref="NotSupportedException"/> atır, boş siyahı QAYTARMIR:</b>
    /// boş siyahı fail-silent olardı — portu implement etməyən adapter işçiyə «cəriməniz yoxdur»
    /// göstərərdi, halbuki cərimə var. Bu bug sinfi layihədə onlarla yerdə düzəldilib.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Fine>> ListVisibleForEmployeeAsync(
        TenantScope tenantScope,
        Guid employeeId,
        Guid? storeId = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IFineRepository.ListVisibleForEmployeeAsync` portunu implement etmir — " +
            "işçiyə görünən cərimələr oxuna bilmir. Boş siyahı QAYTARILMIR: mövcud cəriməni " +
            "«yoxdur» kimi göstərmək hüquqi risk yaradır.");

    /// <summary>Cəriməni yaz və ya yenilə. Use case bu çağırışdan SONRA
    /// <see cref="Fine.CollectEvents"/>-i dispatcher-ə göndərməlidir (CLAUDE.md §3).</summary>
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə imza [Obsolete] — yeni çağırılar
    /// <see cref="SaveAsync(TenantScope, Fine, CancellationToken)"/>-a keçir; scope aqreqatın
    /// <see cref="Fine.TenantId"/>-si ilə <see cref="KompasOS.Core.Infrastructure.TenantScopedRepositoryBase.AssertTenantMatch"/>
    /// ilə tutuşdurulur (cross-tenant yazma cəhdi fail-closed).
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(Fine fine, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu yazı: repository <c>scope.Assert(fine.TenantId, "fine.save")</c> çağıraraq
    /// aqreqat tenant-ı ilə çağıran scope-un uyğunluğunu yoxlayır (Root scope halında yoxlama atılır).
    /// <para>
    /// <b>İMPLEMENTASİYA MÜQAVİLƏSİ (D7 TOCTOU):</b> unikal indeks pozuntusu (Postgres
    /// <c>SqlState 23505</c>) XAM DB istisnası kimi YUXARI SIZMAMALIDIR — indeks adına görə
    /// budaqlanıb tipli domen istisnasına çevrilməlidir (Python
    /// <c>infrastructure/persistence/repositories.py:1608-1644</c> ilə eyni):
    /// <list type="bullet">
    /// <item><c>uq_fines_manual_camera_idempotency_key</c> →
    /// <see cref="DuplicateFineSubmissionException"/> (use case tutur, mövcud sətri qaytarır);</item>
    /// <item><c>uq_fines_one_live_auto_delay_per_leave</c> →
    /// <see cref="ConcurrentVerificationConflictException"/> (QƏSDƏN tutulmur — Saga kompensasiyası);</item>
    /// <item>naməlum indeks → xam istisna (fail-loud, səhv diaqnoz uydurmuruq).</item>
    /// </list>
    /// DB tərəfində müvafiq qismən unikal indekslərin MÖVCUD olması tələb olunur — onlarsız
    /// SELECT→INSERT pəncərəsi açıq qalır və ikiqat klik iki cərimə sətri yarada bilər.
    /// </para>
    /// </summary>
    Task SaveAsync(TenantScope tenantScope, Fine fine, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return SaveAsync(fine, cancellationToken);
#pragma warning restore CS0618
    }
}

/// <summary>
/// D7: <c>idempotency_key</c> DB-də ARTIQ mövcuddur — SELECT ön-yoxlamasını keçmiş, lakin
/// unikal indeksə dəymiş ikinci INSERT (TOCTOU pəncərəsi).
/// <para>
/// <b>Bu, istifadəçiyə göstərilən rədd DEYİL:</b> <c>FineIssuanceUseCase</c> onu tutub SÜKUTLA
/// mövcud cəriməni qaytarır — operatorun nöqteyi-nəzərindən bu, ikinci klik idi və ekran artıq
/// "cərimə yazıldı" gözləyir. Xəta göstərsəydik operator ÜÇÜNCÜ dəfə basardı.
/// Python <c>DuplicateFineSubmissionError</c> köçürməsi.
/// </para>
/// </summary>
public sealed class DuplicateFineSubmissionException : Exception
{
    public DuplicateFineSubmissionException(string message, Guid fineId, Guid? idempotencyKey, Exception? inner = null)
        : base(message, inner)
    {
        FineId = fineId;
        IdempotencyKey = idempotencyKey;
    }

    public Guid FineId { get; }
    public Guid? IdempotencyKey { get; }
}

/// <summary>
/// <c>uq_fines_one_live_auto_delay_per_leave</c> toqquşması — İKİ Kamera Operatoru EYNİ
/// gecikməni EYNİ ANDA təsdiqlədi.
/// <para>
/// <b>İdempotentlik DEYİL, YARIŞ QAPAĞIdır</b> və ona görə
/// <see cref="DuplicateFineSubmissionException"/>-un "tut, mövcudu qaytar" naxışını
/// TƏKRARLAMIR: uduzan operatora ÖZGƏNİN <c>Fine</c> obyektini qaytarsaydıq, Saga addımının
/// "bu addım MƏNİM cəriməmi yaratdı" invariantı pozulardı. QƏSDƏN heç yerdə tutulmur —
/// <c>SagaOrchestrator</c> onu adi addım uğursuzluğu kimi görüb kompensasiya işə salır.
/// Python <c>ConcurrentVerificationConflictError</c> köçürməsi.
/// </para>
/// </summary>
public sealed class ConcurrentVerificationConflictException : Exception
{
    public ConcurrentVerificationConflictException(string message, Guid fineId, Guid? leaveRequestId, Exception? inner = null)
        : base(message, inner)
    {
        FineId = fineId;
        LeaveRequestId = leaveRequestId;
    }

    public Guid FineId { get; }
    public Guid? LeaveRequestId { get; }
}
