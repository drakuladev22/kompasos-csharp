using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Login ekranı üçün aktiv işçilərin qısa siyahısı. RLS icazə verdiyi qədəri qaytarır;
/// verməzsə boş siyahı qayıdır — o zaman "manual daxil et" flow-una keçilir.
/// </summary>
public interface IEmployeeDirectory
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// <paramref name="StoreId"/> ƏLAVƏ EDİLDİ (ui-p1 tələbi, EmployeesListView "Mağaza" sütunu) —
/// GERİYƏ UYUMLU sondan optional parametr, mövcud <c>SupabaseEmployeeDirectory</c> çağırışı
/// dəyişmədən compile olur (dəyər <c>null</c> qalır, sxemaya <c>store_id</c> oxuma İnfrastruktur
/// tərəfinin əlavə etməli olduğu ayrı iş). "Status" (aktiv/məzuniyyətdə/işdən çıxarılıb) sahəsi
/// QƏSDƏN ƏLAVƏ EDİLMƏYİB: bu metod <c>ListActiveAsync</c>-dir — SQL-i HƏMİŞƏ
/// <c>WHERE is_active = TRUE</c> ilə filtrlənir (login/kiosk PIN seçici üçün), ona görə
/// qaytardığı hər sətir artıq "aktiv"dir; "məzuniyyətdə/işdən çıxarılıb" DEYƏRLƏRİ bu axından
/// STRUKTUR OLARAQ görünə BİLMƏZ. Admin "Employees List" ekranı bütün statusları göstərmək
/// istəyirsə, bu, AYRI bir port/sorğu tələb edir (TƏXMİN etmək əvəzinə açıq eskalasiya edildi).
/// </summary>
public sealed record EmployeeSummary(
    Guid Id, string FullName, SystemRole Role, string? Position, Guid? StoreId = null);
