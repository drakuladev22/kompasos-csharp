using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <c>kompasos.notifications</c>-a YAZAN port — başlıqdakı zəngin (<see cref="INotificationInbox"/>)
/// mənbəyi.
///
/// <para>
/// <b>Niyə yazıldı (canlı QA, 2026-09-26):</b> cədvəli oxuyan port var idi, yazan isə YOX —
/// zəng həmişə «bildiriş yoxdur» deyirdi. Elan yayımlandı, tapşırıq verildi, məzuniyyət
/// təsdiqləndi, amma heç biri «Bildirişlər»ə düşmədi; jurnalda isə hər biri
/// <c>DOMAIN_EVENT_NO_HANDLER</c> kimi itirdi.
/// </para>
///
/// <para>
/// <b>Bildiriş ƏLAVƏDİR, əməliyyatın hissəsi deyil:</b> yazı uğursuz olsa iş (təsdiq, nəşr)
/// geri qaytarılmır — çağıran (hadisə emalçısı) istisnanı jurnala yazır. Audit ilə fərq budur:
/// audit izi itə bilməz, bildiriş isə itsə də qərar qüvvədə qalır və ekranda görünür.
/// </para>
///
/// <para>
/// <b>Vaxt yazılmır</b> — <c>created_at</c> DB defoltudur (<c>now()</c>), client saatı
/// sıralamanı pozmasın (TIME-1 ilə eyni prinsip).
/// </para>
/// </summary>
public interface INotificationWriter
{
    /// <summary>Bir işçiyə şəxsi bildiriş.</summary>
    Task WriteAsync(
        TenantScope tenantScope, Guid recipientId, NotificationContent content,
        CancellationToken ct = default);

    /// <summary>
    /// Aktiv işçilərin hər birinə ŞƏXSİ sətir (yayım <c>recipient_id = NULL</c> DEYİL).
    /// <para>
    /// <b>Niyə yayım sətri yox:</b> yayım sətri heç kimdə «oxundu» olmur
    /// (<see cref="INotificationInbox.MarkPersonalAsReadAsync"/> ona toxunmur) — zəngin sayğacı
    /// əbədi dolu qalardı. Üstəlik yayım bütün şirkətə gedir, elan isə yalnız seçilmiş
    /// filiallara ünvanlana bilər.
    /// </para>
    /// </summary>
    /// <param name="storeIds"><c>null</c> — bütün filiallar (mağazası olmayan işçi də daxil);
    /// dolu — yalnız bu filialların işçiləri.</param>
    /// <param name="exceptEmployeeId">Müəllif — öz elanı barədə bildiriş almır.</param>
    /// <returns>Yazılan sətir sayı.</returns>
    Task<int> WriteToActiveEmployeesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds, Guid? exceptEmployeeId,
        NotificationContent content, CancellationToken ct = default);
}

/// <summary>Bildirişin məzmunu. <paramref name="Category"/> zəngdə qruplaşdırma üçündür.</summary>
public sealed record NotificationContent(string Category, string TitleAz, string BodyAz, bool IsCritical = false);
