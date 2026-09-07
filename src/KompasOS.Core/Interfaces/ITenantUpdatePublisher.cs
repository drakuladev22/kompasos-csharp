using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Yeni buraxılışın MÜŞTƏRİNİN öz bazasına yayımlanması.
///
/// <para>
/// <b>Niyə lazımdır.</b> <c>AutoUpdateService</c> manifesti müştərinin ÖZ bazasından oxuyur
/// (<c>kompasos.app_versions</c> + <c>app_version_tenant_targets</c>) — bu, qəsdən belədir:
/// yeniləmə yoxlaması müştərinin vendor serverinə çıxmasını tələb etməməlidir. Lakin həmin
/// cədvəllərə YAZAN heç nə yox idi: yeganə yazıcı <c>InMemoryAppVersionStore</c> idi, yəni
/// cədvəl həmişə boş qalırdı. Vendor paneli isə yalnız <c>vendor.update_broadcasts</c>-a
/// yazırdı — müştəri oranı heç vaxt oxumur.
/// </para>
///
/// <para>
/// <b>Nəticə:</b> yeniləmə zənciri iki yerdən qırıq idi — tetikleyici yox (bax
/// <c>AutoUpdateWorker</c>) və mənbə boş. Bu port ikincisini bağlayır.
/// </para>
///
/// <para>
/// <b>Növbə YOXDUR — qəsdən.</b> Lisenziya bloklaması gecikə bilməz, ona görə orada outbox
/// var. Yeniləmə yayımı isə operator qərarıdır və əlçatmaz müştəri üçün düzgün cavab
/// «getmədi, yenidən cəhd edin»dir: sükutla növbəyə qoysaydıq, operator paneldə «yayıldı»
/// görüb işi bitmiş sayardı, halbuki versiya heç vaxt çatmaya bilərdi. Nəticə hər müştəri
/// üçün AYRICA sətirdə göstərilir.
/// </para>
/// </summary>
public interface ITenantUpdatePublisher
{
    /// <summary>Versiyanı müştərinin bazasına yazır və həmin tenant-i ona hədəfləyir.</summary>
    Task<TenantUpdatePublishResult> PublishAsync(
        TenantUpdatePublication publication, CancellationToken ct = default);
}

/// <summary>Müştəri bazasına yazılacaq buraxılış.</summary>
/// <param name="TenantId">Hədəf şirkət.</param>
/// <param name="Version">Semantik versiya (məs. <c>1.2.0</c>).</param>
/// <param name="DownloadUrl">
/// Paketin ünvanı. <b>HTTPS məcburidir</b> — <c>AutoUpdateService</c> http:// ünvanı rədd edir
/// (kompromis olunmuş manifest MITM üçün vektor olardı).
/// </param>
/// <param name="Sha256">
/// Paketin SHA-256 hash-i, 64 simvol kiçik hex. Müştəri bazasındakı CHECK məhdudiyyəti də
/// eyni formatı tələb edir; format burada da yoxlanılır ki, səhv operator girişi anlaşılan
/// mesajla dayansın, DB xətası kimi yox.
/// </param>
/// <param name="Mandatory">Məcburi buraxılışdır (müştəri təxirə sala bilməz).</param>
/// <param name="Reason">Hədəfləmə səbəbi — müştəri bazasında audit sətri kimi qalır.</param>
/// <param name="ActorId">Yayımı edən Master aktoru.</param>
public sealed record TenantUpdatePublication(
    Guid TenantId,
    string Version,
    Uri DownloadUrl,
    string Sha256,
    bool Mandatory,
    string Reason,
    Guid ActorId);

/// <param name="Outcome">
/// <see cref="TenantLicensePushOutcome.Delivered"/> — müştəri bazasına yazıldı;
/// <see cref="TenantLicensePushOutcome.Queued"/> — müştəri əlçatan deyil (növbə YOXDUR,
/// yenidən cəhd operatorundur); <see cref="TenantLicensePushOutcome.NoEndpoint"/> — ünvan
/// qeyd olunmayıb; <see cref="TenantLicensePushOutcome.Rejected"/> — yazı rədd edildi.
/// </param>
/// <param name="MessageAz">İstifadəçiyə göstərilən cümlə. <b>Sirr saxlamır.</b></param>
public sealed record TenantUpdatePublishResult(
    TenantLicensePushOutcome Outcome,
    string MessageAz);
