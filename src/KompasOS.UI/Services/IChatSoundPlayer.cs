using System;
using System.Media;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Yeni söhbət mesajı gələndə səs siqnalı.
///
/// <para>
/// <b>Niyə ayrıca port:</b> testlər ViewModel-i qurub poll dövrünü işlədir — port olmasaydı
/// hər test qaçışında maşın səs çıxarardı və CI-də səbəbsiz gecikmə yaranardı. Qərar
/// (Root parametri açıqdırmı, mesaj həqiqətən YENİdirmi) ViewModel-də qalır; port yalnız
/// «səsi çıxar» əmrini icra edir.
/// </para>
/// </summary>
public interface IChatSoundPlayer
{
    void PlayNewMessage();
}

/// <summary>
/// Əməliyyat sisteminin öz bildiriş səsi.
///
/// <para>
/// <b>Niyə öz <c>.wav</c> faylımız DEYİL:</b> üç səbəb. (1) Paketə binar aktiv əlavə etmək
/// quraşdırıcının ölçüsünü və imza sahəsini artırır. (2) Sistem səsi istifadəçinin OS
/// səviyyəsindəki «səssiz rejim» və əlçatanlıq parametrlərinə AVTOMATİK tabedir — öz
/// faylımız isə onları yan keçərdi və mağaza zalında gözlənilməz səs çıxarardı.
/// (3) İstifadəçi sistem səsini özü dəyişə bilir; bizim fayl belə bir imkan verməzdi.
/// </para>
///
/// <para>
/// <b>Uğursuzluq udulur:</b> səs qurğusu olmayan (və ya audio xidməti dayanmış) terminalda
/// istisna atmaq söhbət yenilənməsini dayandırardı — mesaj isə ekranda onsuz da görünür.
/// Səs rahatlıqdır, məzmun işdir.
/// </para>
/// </summary>
public sealed class SystemChatSoundPlayer : IChatSoundPlayer
{
    private readonly ILogger<SystemChatSoundPlayer> _log;

    public SystemChatSoundPlayer(ILogger<SystemChatSoundPlayer> log)
        => _log = log ?? throw new ArgumentNullException(nameof(log));

    public void PlayNewMessage()
    {
        try
        {
            SystemSounds.Asterisk.Play();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "CHAT_SOUND_UNAVAILABLE");
        }
    }
}
