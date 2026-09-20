using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// FİLİAL BAŞINA TƏLƏB OLUNAN İŞÇİ SAYI.
///
/// <para>
/// <b>Nə üçün var:</b> növbə dəyişmə təsdiqlənəndə həmin gün işçinin planı istirahətə
/// çevrilir və növbəni heç kim örtmür. Planlaşdırma indiyədək yalnız məzuniyyət
/// üst-üstə düşməsini, əmək qanunu və sənəd xəbərdarlıqlarını görürdü — İŞÇİ
/// ÇATIŞMAZLIĞINI yox, çünki «bu filialda gündə ən azı neçə nəfər olmalıdır» məlumatı
/// heç yerdə saxlanmırdı.
/// </para>
///
/// <para>
/// <b>Niyə <c>system_limits</c>-də deyil:</b> Root parametrləri BÜTÜN şirkət üçün tək
/// dəyər saxlayır. Tələb isə filialdan-filiala dəyişir (CLAUDE.md §5 cədvəlindəki
/// «limit» sətri bura uyğun gəlmir) — ona görə öz cədvəlindədir.
/// </para>
///
/// <para>
/// <b>Tələb qoyulmayıbsa yoxlama da yoxdur.</b> Sətir yoxdursa (və ya
/// <c>011-store-staffing.sql</c> hələ tətbiq olunmayıbsa) xəbərdarlıq hesablanmır.
/// Uydurma defolt («hər filialda ən azı 2 nəfər») daha pis olardı: yanlış siqnal
/// planlayıcını xəbərdarlıqlara etinasız edər və həqiqi çatışmazlıq da itərdi.
/// </para>
/// </summary>
public interface IStoreStaffingRepository
{
    /// <summary>
    /// Şirkətin bütün filialları üçün tələb — <c>storeId → say</c>.
    /// Tələb qoyulmamış filial siyahıda OLMUR (boş lüğət tamamilə normal haldır).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> ListAsync(
        TenantScope tenantScope, CancellationToken ct = default);

    /// <summary>
    /// Tək filialın tələbi. Qoyulmayıbsa <c>null</c> — <c>0</c>-dan FƏRQLİDİR:
    /// <c>0</c> «açıq şəkildə yoxlamadan çıxarılıb», <c>null</c> «heç vaxt təyin
    /// edilməyib» deməkdir. Ekran bu ikisini fərqli göstərir.
    /// </summary>
    Task<int?> GetAsync(TenantScope tenantScope, Guid storeId, CancellationToken ct = default);

    /// <summary>
    /// Tələbi yazır (upsert). <paramref name="requiredStaffCount"/> <c>0</c> olduqda
    /// sətir SİLİNMİR — «yoxlamadan çıxarıldı» qərarı da qərardır və audit izi qalmalıdır.
    /// </summary>
    Task SetAsync(
        TenantScope tenantScope, Guid storeId, int requiredStaffCount, Guid actorId,
        CancellationToken ct = default);
}
