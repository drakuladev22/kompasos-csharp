using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <c>kompasos.notifications</c> — istifadəçinin SAXLANILMIŞ bildirişləri (başlıqdakı zəng).
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> cədvəl bazada mövcud idi, C#-da isə heç bir oxu yolu yox idi.
/// Başlıqdakı zəng düyməsi tamamilə dekorativ idi — <c>UnreadCount</c> sabit <c>0</c> ilə
/// bağlanmışdı və düymə heç nə açmırdı.
/// </para>
///
/// <para>
/// <b><see cref="INotificationService"/>-dən fərqi</b> (adlar oxşardır, işləri deyil): o,
/// qısa müddətli SNACKBAR göstərir — ekranda bir neçə saniyə qalır və heç yerə yazılmır.
/// Bu port isə bazada DURAN sətirləri oxuyur: istifadəçi proqramı bağlayıb açsa da onlar
/// yerində qalır.
/// </para>
///
/// <para>
/// <b>ALICI SEMANTİKASI — <c>recipient_id</c> NULLABLE-dır:</b>
/// </para>
/// <list type="bullet">
///   <item>dolu → yalnız həmin işçiyə aid şəxsi bildiriş;</item>
///   <item><c>NULL</c> → tenant-in HAMISINA yayım (bayram, elan və s.).</item>
/// </list>
/// <para>
/// Sorğu hər iki halı qaytarmalıdır. Yalnız <c>recipient_id = @me</c> yazılsaydı, yayım
/// bildirişləri HEÇ KİMƏ görünməzdi — və bu, xəta kimi yox, «bildiriş yoxdur» kimi
/// görünərdi.
/// </para>
///
/// <para>
/// <b>Tenant izolyasiyası MƏCBURİDİR;</b> Root (cross-tenant) scope ilə çağırış qadağandır —
/// bir şirkətin bildirişi digərinin başlığında görünə bilməz.
/// </para>
/// </summary>
public interface INotificationInbox
{
    /// <summary>
    /// Ən yeni bildirişlər (oxunmuş + oxunmamış), <c>created_at</c> azalan sıra ilə.
    /// <para>
    /// Oxunmuşlar da qaytarılır: dropdown «gələnlər qutusu»dur, yalnız oxunmamışların
    /// siyahısı deyil — istifadəçi dünən oxuduğu bildirişi yenidən tapa bilməlidir.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<InboxNotification>> ListRecentAsync(
        TenantScope tenantScope, Guid employeeId, int limit, CancellationToken ct = default);

    /// <summary>
    /// Görünən bildirişləri oxunmuş işarələyir.
    /// <para>
    /// <b>Yayım sətirlərinə TOXUNMUR.</b> <c>recipient_id IS NULL</c> olan sətir bütün
    /// şirkətə aiddir; onu bir nəfərin oxuması «hamı oxudu» demək deyil və o sətri
    /// işarələmək digər işçilərin bildirişini sükutla yox edərdi. Yalnız şəxsi sətirlər
    /// işarələnir.
    /// </para>
    /// </summary>
    /// <returns>Oxunmuş işarələnən sətir sayı.</returns>
    Task<int> MarkPersonalAsReadAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default);
}

/// <summary>
/// Başlıq dropdown-unun göstərdiyi bir sətir.
/// </summary>
/// <param name="IsBroadcast">
/// <c>recipient_id IS NULL</c> — şirkətə ünvanlanmış bildiriş. UI bunu ayırd edə bilməlidir:
/// yayım sətri «oxundu» edilmir, ona görə istifadəçi onun niyə solğunlaşmadığını anlamalıdır.
/// </param>
public sealed record InboxNotification(
    Guid Id,
    string Category,
    string TitleAz,
    string BodyAz,
    bool IsCritical,
    bool IsBroadcast,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt)
{
    /// <summary>Oxunmamış = <c>read_at</c> boşdur.</summary>
    public bool IsUnread => ReadAt is null;
}
