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
    /// <param name="onceSince">
    /// Verilibsə: həmin andan bəri eyni alıcıya eyni kateqoriya + başlıqla bildiriş artıq
    /// yazılıbsa, TƏKRAR yazılmır. Gündəlik bildirişlər (ad günü, «sabah bayramdır») üçündür —
    /// proqram şəbəkədə bir neçə kompüterdə eyni anda işləyir və hər biri eyni günü emal edir.
    /// </param>
    /// <returns>Yazılan sətir sayı (0 və ya 1).</returns>
    Task<int> WriteAsync(
        TenantScope tenantScope, Guid recipientId, NotificationContent content,
        CancellationToken ct = default, DateTimeOffset? onceSince = null);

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
    /// <param name="onceSince">Bax <see cref="WriteAsync"/> — təkrarın qarşısı alıcı başına.</param>
    Task<int> WriteToActiveEmployeesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds, Guid? exceptEmployeeId,
        NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null);

    /// <summary>
    /// Qərarı VERƏ BİLƏN hər kəsə — sorğu (məzuniyyət, köçürmə, etiraz, eskalasiya) onların
    /// təsdiqini gözləyir.
    /// <para>
    /// <b>Alıcılar canlı səlahiyyətdəndir</b> (rol defoltu + fərdi GRANT/DENY), rol adından yox:
    /// Root/CEO flag-i başqasına həvalə edəndə bildiriş də onunla gedir, DENY alan isə almır.
    /// Rol siyahısı koda yazılsaydı, «görmək = səlahiyyət» qaydasının əksi olardı — qərar verə
    /// bilməyən adam «sizi gözləyir» bildirişi alardı.
    /// </para>
    /// <para>
    /// <b>Filial sərhədi:</b> mağaza-pilləli rollar (menecer, kamera, satıcı pilləsi) yalnız
    /// ÖZ filialının (kamera üçün təyin olunduğu filialların) sorğusunu alır — başqa filialın
    /// sorğusunu onsuz da aça bilməzlər. Şirkət səviyyəli rollar (HR, Admin, CEO) hamısını alır.
    /// </para>
    /// <para>
    /// <b>Root alıcı deyil:</b> Root təchizatçının hesabıdır; müştərinin gündəlik sorğuları onun
    /// qutusuna düşməməlidir.
    /// </para>
    /// </summary>
    /// <param name="subjectEmployeeId">Sorğunun sahibi. ÖZÜ alıcı olmur (öz sorğusunu təsdiq edə
    /// bilməz); <paramref name="storeId"/> verilməyibsə filial onun filialıdır; mətndəki
    /// <see cref="NotificationContent.SubjectNameToken"/> onun adı ilə əvəzlənir.</param>
    /// <param name="storeId">Sorğunun filialı. Hər ikisi boşdursa yalnız şirkət səviyyəli
    /// sahiblər alır.</param>
    /// <param name="onceSince">Bax <see cref="WriteAsync"/> — təkrarın qarşısı alıcı başına
    /// (məs. «ehtiyat nüsxə alınmadı» gündə bir dəfə, hər tikdə yox).</param>
    /// <returns>Yazılan sətir sayı.</returns>
    Task<int> WriteToPermissionHoldersAsync(
        TenantScope tenantScope, Permission permission, Guid? subjectEmployeeId, Guid? storeId,
        NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null);
}

/// <summary>Bildirişin məzmunu. <paramref name="Category"/> zəngdə qruplaşdırma üçündür.</summary>
public sealed record NotificationContent(string Category, string TitleAz, string BodyAz, bool IsCritical = false)
{
    /// <summary>
    /// <see cref="INotificationWriter.WriteToPermissionHoldersAsync"/>-da sorğu sahibinin adı ilə
    /// əvəzlənən işarə. <b>Niyə əvəzləmə SQL-dədir:</b> ad üçün ayrıca oxu hər bildirişə
    /// ikinci bağlantı gediş-gəlişi əlavə edərdi (pooler 15 bağlantılıqdır).
    /// </summary>
    public const string SubjectNameToken = "{işçi}";
}
