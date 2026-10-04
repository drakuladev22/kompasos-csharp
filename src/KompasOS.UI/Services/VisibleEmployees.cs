using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Aktorun GÖRDÜYÜ aktiv işçilər — filial əhatəsi üzrə. «İşçilər» siyahısı, idarəetmə
/// panelinin «Aktiv işçilər» kartı və «Analitika» eyni yerdən oxuyur.
///
/// <para>
/// <b>Niyə ortaq köməkçi (canlı QA, 2026-10-04):</b> süzgəc yalnız siyahıda idi, kart və
/// analitika isə şirkətin bütün işçilərini sayırdı — mağaza meneceri siyahıda 10, digər iki
/// ekranda 36 görürdü, yəni başqa filialların ölçüsü və rol tərkibi ona açıq idi. Ekranlar
/// ayrı yazılanda biri gec-tez geri qalır.
/// </para>
/// <para>
/// Filial səviyyəli aktor üçün hər filial AYRICA soruşulur (<c>ListActiveByStoreAsync</c>):
/// şirkət siyahısı <c>LIMIT 200</c> ilə bağlıdır və onu client-də süzmək böyük şəbəkədə
/// menecerin öz işçilərini sükutla düşürərdi. Menecerin filialı adətən 1–2-dir.
/// </para>
/// </summary>
public static class VisibleEmployees
{
    public static async Task<IReadOnlyList<EmployeeSummary>> ListAsync(
        IEmployeeDirectory directory, ICurrentActorContext actor, ILogger? log = null)
    {
        var storeScope = actor.CurrentStoreScope;
        if (storeScope.Category == StoreScopeCategory.AllStores)
            return await directory.ListActiveAsync(actor.CurrentScope).ConfigureAwait(true);

        var visible = new List<EmployeeSummary>();
        try
        {
            foreach (var storeId in storeScope.StoreIds)
                visible.AddRange(await directory.ListActiveByStoreAsync(actor.CurrentScope, storeId).ConfigureAwait(true));
        }
        catch (NotSupportedException ex)
        {
            // Adapter filial sorğusunu bilmirsə şirkət siyahısı süzülür — boş siyahıdan yaxşıdır.
            log?.LogDebug(ex, "EMPLOYEES_STORE_PORT_MISSING");
            var all = await directory.ListActiveAsync(actor.CurrentScope).ConfigureAwait(true);
            return all.Where(e => e.StoreId is Guid s && storeScope.CoversStore(s)).ToList();
        }
        return visible.GroupBy(e => e.Id).Select(g => g.First()).ToList();
    }
}
