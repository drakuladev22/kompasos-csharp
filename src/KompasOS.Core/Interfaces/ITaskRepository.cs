using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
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

    /// <summary>
    /// İŞÇİNİN ÖZ hələ bağlanmamış tapşırıqları — kiosk «Tapşırıqlar» kartı və «Tapşırıqlarım»
    /// ekranı üçün (Python <c>PostgresTaskRepository.list_for_assignee(open_only=True)</c>).
    /// <para>
    /// <b>«Bağlanmamış» = <see cref="TaskStatusExtensions.IsOutstanding"/></b>, yəni
    /// <c>APPROVED</c> və <c>CANCELLED</c> XARİCİNDƏ hər şey. <c>EVIDENCE_SUBMITTED</c>
    /// QƏSDƏN daxildir: işçi sübutu göndərib, amma tapşırıq hələ təsdiqlənməyib — onu
    /// siyahıdan çıxarmaq «işim qurtardı» təəssüratı yaradardı, halbuki rədd edilə bilər
    /// (öz-düzəliş sorğusu da məhz bu statusda yaşayır).
    /// </para>
    /// <para>
    /// <b><see cref="ListOverdueUnescalatedAsync"/> ilə qarışdırılmır:</b> o, TENANT üzrə
    /// planlayıcı görünüşüdür. İşçiyə başqasının tapşırığını göstərmək məlumat sızmasıdır —
    /// ona görə süzgəc <c>assignee_id</c> üzrədir və mağaza filtri YOXDUR (tapşırıq şəxsə
    /// verilir, mağazaya yox).
    /// </para>
    /// <para>
    /// <b>Default impl QƏSDƏN <see cref="NotSupportedException"/> atır, boş siyahı QAYTARMIR:</b>
    /// boş siyahı fail-silent olardı — portu implement etməyən adapter işçiyə «tapşırığınız
    /// yoxdur» göstərərdi, halbuki tapşırıq var və son tarixi keçir. Naxış qaynağı:
    /// <see cref="IFineRepository.ListVisibleForEmployeeAsync"/>.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<TaskItem>> ListOpenForAssigneeAsync(
        TenantScope tenantScope, Guid assigneeId, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `ITaskRepository.ListOpenForAssigneeAsync` portunu implement etmir — " +
            "işçinin açıq tapşırıqları oxuna bilmir. Boş siyahı QAYTARILMIR: mövcud tapşırığı " +
            "«yoxdur» kimi göstərmək işçini son tarixi buraxmağa aparır.");

    /// <summary>
    /// FİLİALIN tapşırıqları — «kimlər görsün» sualının cavabı BAYRAQ deyil, <see cref="StoreScope"/>-dur.
    /// <para>
    /// <b>Niyə parametr <see cref="StoreScope"/>-dur, <c>IReadOnlyCollection&lt;Guid&gt;</c> deyil:</b>
    /// boş siyahı «heç bir mağaza» ilə «bütün mağazalar» arasında seçim etmir — məhz bu ikili
    /// mənanın qarşısını almaq üçün <see cref="StoreScope"/> tipi yaradılıb (bax onun XML-doc-u).
    /// Süzgəc qərarı BİR yerdə qalır: <see cref="StoreScopeCategory.AllStores"/> → mağaza şərti
    /// YOX (tenant filtri qalır), <c>ForStores</c>/<c>SingleStore</c> → <c>store_id = ANY(...)</c>.
    /// </para>
    /// <para>
    /// <b><c>store_id IS NULL</c> (şəbəkə-səviyyəli tapşırıq) YALNIZ <c>AllStores</c>-a görünür.</b>
    /// Filial menecerinə heç bir filiala bağlanmamış tapşırığı göstərmək «bu mənim filialımdır»
    /// yanlış oxunuşunu yaradar; fail-closed istiqamət seçilib.
    /// </para>
    /// <para>
    /// <b>Default impl QƏSDƏN atır</b> — <see cref="ListOpenForAssigneeAsync"/> ilə eyni
    /// əsaslandırma: boş siyahı «filialda tapşırıq yoxdur» kimi oxunar, halbuki port sadəcə
    /// implement edilməyib.
    /// </para>
    /// </summary>
    /// <param name="outstandingOnly">
    /// <c>true</c> → yalnız bağlanmamış (<see cref="TaskStatusExtensions.IsOutstanding"/>);
    /// <c>false</c> → tarixçə də daxil (təsdiqlənmiş/ləğv edilmiş).
    /// </param>
    Task<IReadOnlyList<TaskItem>> ListForStoreScopeAsync(
        StoreScope storeScope, bool outstandingOnly, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `ITaskRepository.ListForStoreScopeAsync` portunu implement etmir — " +
            "filialın tapşırıqları oxuna bilmir. Boş siyahı QAYTARILMIR: mövcud tapşırığı " +
            "«yoxdur» kimi göstərmək meneceri filialın işi görülüb sanmağa aparır.");

    /// <summary>
    /// TƏSDİQ GÖZLƏYƏN tapşırıqlar — Python <c>TaskRepository.list_awaiting_review</c> qarşılığı
    /// (<c>status = EVIDENCE_SUBMITTED</c>). Bu, <c>can_approve_task_evidence</c> sahibinin
    /// inbox-udur; icazə yoxlaması USE CASE qatındadır, port sadəcə <see cref="StoreScope"/>
    /// kəsimini tətbiq edir.
    /// <para>
    /// <b>Python-dan FƏRQ (bilərəkdən daraldılıb):</b> orada sorğu bütün tenant üzrə idi
    /// (<c>list_awaiting_review(tenant_id)</c>). Burada mağaza kəsimi əlavə olunub — filial
    /// meneceri başqa filialın sübutunu görməməlidir. Genişlətmə deyil, DARALTMA-dır.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<TaskItem>> ListAwaitingReviewAsync(
        StoreScope storeScope, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `ITaskRepository.ListAwaitingReviewAsync` portunu implement etmir — " +
            "təsdiq növbəsi oxuna bilmir. Boş siyahı QAYTARILMIR: gözləyən sübutu «yoxdur» kimi " +
            "göstərmək işçini cavabsız qoyur və son tarix onun əleyhinə işləyir.");

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(TaskItem task, CancellationToken ct = default);
}
