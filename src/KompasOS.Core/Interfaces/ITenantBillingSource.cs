using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Reminders;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// #30 — ödəniş xatırlatmalarının MƏNBƏYİ: hansı müştərinin ödənişi nə vaxt bitir.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="UseCases.PaymentRemindersUseCase"/> tam yazılmışdı,
/// göndərici (Telegram dekoratoru) və idempotentlik jurnalı da mövcud idi — LAKİN
/// <c>RunAsync</c>-ə veriləcək <see cref="TenantBilling"/> siyahısını qaytaran HEÇ NƏ yox idi.
/// Yəni zəncirin ilk halqası boş idi və planlayıcı yazıla bilməzdi: nəticədə lisenziya
/// müddəti bitən müştəri HEÇ BİR xəbərdarlıq almırdı və sahibkar bunu yalnız müştəri
/// zəng edəndə öyrənirdi.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca port (abunəlik anbarından oxumaq əvəzinə):</b> vendor tərəfdəki
/// <c>IVendorSubscriptionRepository</c> lisenziya STATUSUNU daşıyır — müştərinin adı,
/// əlaqə e-poçtu və ödəniş tarixi orada YOXDUR. Xatırlatma isə məhz bu üç sahəni tələb edir.
/// İki fərqli sual, iki fərqli port.
/// </para>
/// </summary>
public interface ITenantBillingSource
{
    /// <summary>
    /// Xatırlatma üçün namizəd müştəriləri qaytarır.
    ///
    /// <para>
    /// <b>Süzgəc anbarda DEYİL, use-case-dədir:</b> burada «bugün kimə yazmaq lazımdır»
    /// qərarı verilmir — bütün aktiv müştərilər qaytarılır və mərhələ seçimini
    /// <see cref="UseCases.PaymentRemindersUseCase.BuildMessage"/> edir. Qərarı iki yerə
    /// bölmək cədvəlin (offset günləri) Root paneldən dəyişməsini mənasız edərdi.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<TenantBilling>> ListAsync(
        TenantScope tenantScope, CancellationToken ct = default);
}
