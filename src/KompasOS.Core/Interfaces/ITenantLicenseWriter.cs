using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Vendor panelindən MÜŞTƏRİNİN öz bazasına lisenziya vəziyyətinin yazılması.
///
/// <para>
/// <b>Niyə lazımdır.</b> Müştəri tətbiqi lisenziyanı ÖZ bazasından oxuyur
/// (<c>kompasos.license_tenants</c>) — bu oxu yolu qəsdən oflayn işləyir və vendor
/// serverindən asılı deyil. Vendor paneli isə vəziyyəti yalnız ÖZ bazasında dəyişirdi.
/// Nəticə: paneldə «bloklandı» yazılırdı, müştəri isə heç nə hiss etmirdi — yəni
/// lisenziya idarəsi ƏSLİNDƏ İŞLƏMİRDİ.
/// </para>
///
/// <para>
/// <b>Seçilmiş arxitektura:</b> panel müştərinin bazasına QISA ÖMÜRLÜ bağlantı açır və
/// sətri yeniləyir. Müştəri DSN-i vendor bazasında <b>şifrəli</b> saxlanılır. Alternativ
/// — müştərinin vendor serverinə sorğu göndərməsi — rədd edildi: o, müştərinin daimi
/// internetini tələb edərdi və oflayn işləmə vədini pozardı.
/// </para>
///
/// <para>
/// <b>Müştəri oflayndırsa nə olur:</b> sifariş növbəyə (<c>vendor.tenant_license_outbox</c>)
/// düşür və fon işçisi onu təkrar cəhd edir. Panel bunu GİZLƏTMİR — nəticə
/// <see cref="TenantLicensePushOutcome.Queued"/> qayıdır. Sükutla «oldu» demək panelin
/// yalan danışması olardı.
/// </para>
/// </summary>
public interface ITenantLicenseWriter
{
    /// <summary>Bir tenant-in lisenziya sətrini onun öz bazasında yeniləyir (və ya növbəyə qoyur).</summary>
    Task<TenantLicensePushResult> PushAsync(TenantLicensePush push, CancellationToken ct = default);

    /// <summary>
    /// Növbədə qalmış çatdırılmamış sifarişləri təkrar cəhd edir; çatdırılanların sayını qaytarır.
    /// Fon işçisi tərəfindən çağırılır.
    /// </summary>
    Task<int> DrainPendingAsync(CancellationToken ct = default);

    /// <summary>
    /// Müştərinin baza ünvanını qeyd edir. DSN <b>şifrələnib</b> saxlanılır; köhnə ünvan
    /// silinmir, <c>revoked</c> işarələnir — «hansı serverə yazırdıq?» sualı insidentdən
    /// sonra cavablanmalıdır.
    /// </summary>
    Task<TenantEndpointRegistration> RegisterEndpointAsync(
        Guid tenantId, string postgresDsn, Guid masterActorId, CancellationToken ct = default);

    /// <summary>Bir tenant üçün son çatdırılma cəhdləri — paneldə «həqiqətən çatdımı?» sualı üçün.</summary>
    Task<IReadOnlyList<TenantLicenseDelivery>> ListDeliveriesAsync(
        Guid tenantId, int limit = 20, CancellationToken ct = default);
}

/// <summary>
/// Müştəri bazasına yazılacaq vəziyyət.
/// </summary>
/// <param name="TenantId">Hədəf şirkət.</param>
/// <param name="DesiredStatus">Yeni lisenziya statusu.</param>
/// <param name="ExpiresAt">
/// Lisenziyanın bitmə anı. <c>null</c> qalsa müştəri tərəfi <c>next_payment_date</c>-ə,
/// o da yoxdursa «müddətsiz»ə düşür — ona görə uzatma əməliyyatında MÜTLƏQ verilir.
/// </param>
/// <param name="GraceDays">Bitmədən sonrakı güzəşt pəncərəsi (gün).</param>
/// <param name="Reason">Audit üçün səbəb — müştəri tərəfdə <c>deactivation_reason</c>-a düşür.</param>
/// <param name="ActorId">Əməliyyatı edən Master aktoru.</param>
public sealed record TenantLicensePush(
    Guid TenantId,
    TenantLicenseState DesiredStatus,
    DateTimeOffset? ExpiresAt,
    int GraceDays,
    string Reason,
    Guid ActorId);

/// <summary>
/// Müştəri bazasındakı <c>kompasos.license_status</c> enum-unun kod tərəfi qarşılığı.
///
/// <para>
/// <b>Niyə ayrıca enum, <c>TenantSubscriptionStatus</c> DEYİL:</b> vendor tərəfdəki abunəlik
/// beş vəziyyət daşıyır (<c>KillSwitched</c> daxil), müştəri bazasının enum-u isə ÜÇ. İki
/// anlayışı bir tipdə birləşdirmək «KillSwitched-i necə yazaq?» sualını hər çağırış yerinə
/// yayardı. Xəritələmə BİR yerdə, açıq şəkildə olur.
/// </para>
/// </summary>
public enum TenantLicenseState
{
    /// <summary><c>AKTIV</c> — müştəri normal işləyir.</summary>
    Active = 0,

    /// <summary><c>ODENIS_GOZLENILIR</c> — ödəniş gözlənilir, lakin bloklanmayıb.</summary>
    PaymentPending = 1,

    /// <summary><c>DEAKTIV</c> — müştəri tərəfi lisenziya qapısını bağlayır.</summary>
    Deactivated = 2,
}

/// <summary><see cref="ITenantLicenseWriter.PushAsync"/> nəticəsi.</summary>
public enum TenantLicensePushOutcome
{
    /// <summary>Müştəri bazasına YAZILDI — vəziyyət dərhal qüvvədədir.</summary>
    Delivered = 0,

    /// <summary>Müştəri əlçatan deyil — sifariş növbədədir, fon işçisi təkrar cəhd edəcək.</summary>
    Queued = 1,

    /// <summary>
    /// Bu tenant üçün DSN qeyd olunmayıb. Növbəyə qoymağın MƏNASI YOXDUR — hara yazacağımız
    /// bilinmir. Operator əvvəlcə ünvanı qeyd etməlidir.
    /// </summary>
    NoEndpoint = 2,

    /// <summary>
    /// Bağlantı açıldı, lakin yazı rədd edildi (sxem yoxdur, icazə çatmır, sətir tapılmadı).
    /// Təkrar cəhd bunu düzəltməyəcək — operator müdaxiləsi lazımdır.
    /// </summary>
    Rejected = 3,
}

/// <param name="Outcome">Nəticə.</param>
/// <param name="MessageAz">İstifadəçiyə göstərilən cümlə. <b>Sirr saxlamır</b> — DSN düşmür.</param>
/// <param name="OutboxId">Növbəyə düşübsə sifarişin kimliyi (izləmək üçün).</param>
public sealed record TenantLicensePushResult(
    TenantLicensePushOutcome Outcome,
    string MessageAz,
    Guid? OutboxId = null);

/// <param name="HostHint">
/// Yalnız <c>host:port</c>. İstifadəçi adı və parol <b>daxil deyil</b> — bu sətir paneldə
/// görünür və skrinşota düşə bilər.
/// </param>
/// <param name="ReplacedPrevious">Əvvəlki ünvan <c>revoked</c> işarələndi.</param>
public sealed record TenantEndpointRegistration(string HostHint, bool ReplacedPrevious);

/// <summary>Bir çatdırılma cəhdinin nəticəsi (paneldə tarixçə).</summary>
/// <param name="CreatedAt">Sifarişin yaradılma anı.</param>
/// <param name="DesiredStatus">Nə yazılmaq istənilirdi.</param>
/// <param name="Attempts">Neçə cəhd edilib.</param>
/// <param name="DeliveredAt">Çatdırılıbsa — nə vaxt.</param>
/// <param name="LastError">Son xəta (sirr saxlamır).</param>
public sealed record TenantLicenseDelivery(
    DateTimeOffset CreatedAt,
    TenantLicenseState DesiredStatus,
    int Attempts,
    DateTimeOffset? DeliveredAt,
    string? LastError);
