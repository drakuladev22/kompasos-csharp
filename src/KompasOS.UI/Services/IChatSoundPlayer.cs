using System;
using System.Media;
using System.Runtime.InteropServices;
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
/// Zəngə yeni bildiriş düşəndə səs siqnalı — <see cref="IChatSoundPlayer"/> ilə eyni səbəbdən
/// ayrıca port (testlər səs çıxarmasın). Qərar (Root açarı, bildiriş həqiqətən YENİdirmi)
/// çağıranda qalır.
/// </summary>
public interface INotificationSoundPlayer
{
    void PlayNewNotification();
}

/// <summary>
/// Əməliyyat sisteminin öz səs sxemi.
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
/// <b>İki FƏRQLİ səs (2026-09-27):</b> söhbət Windows-un «Ani mesaj» səsini
/// (<c>Notification.IM</c>), zəng isə «Bildiriş» səsini (<c>Notification.Default</c>) çalır —
/// əvvəl hər ikisi <c>SystemSounds.Asterisk</c> idi və istifadəçi səsdən nəyin gəldiyini
/// ayıra bilmirdi. Hər ikisi Windows «Səslər» panelindəki adlandırılmış hadisələrdir:
/// istifadəçi onları ayrıca dəyişə və ya söndürə bilir. Sxemdə hadisə yoxdursa
/// (<c>SND_NODEFAULT</c> ilə <c>PlaySound</c> <c>false</c> qaytarır) köhnə davranışa —
/// <c>SystemSounds.Asterisk</c>-ə düşülür.
/// </para>
///
/// <para>
/// <b>Uğursuzluq udulur:</b> səs qurğusu olmayan (və ya audio xidməti dayanmış) terminalda
/// istisna atmaq söhbət/zəng yenilənməsini dayandırardı — məzmun isə ekranda onsuz da görünür.
/// Səs rahatlıqdır, məzmun işdir.
/// </para>
/// </summary>
public sealed class SystemChatSoundPlayer : IChatSoundPlayer, INotificationSoundPlayer
{
    private const string ChatAlias = "Notification.IM";
    private const string NotificationAlias = "Notification.Default";

    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndAlias = 0x0001_0000;

    private readonly ILogger<SystemChatSoundPlayer> _log;

    public SystemChatSoundPlayer(ILogger<SystemChatSoundPlayer> log)
        => _log = log ?? throw new ArgumentNullException(nameof(log));

    public void PlayNewMessage() => Play(ChatAlias, "CHAT_SOUND_UNAVAILABLE");

    public void PlayNewNotification() => Play(NotificationAlias, "NOTIFICATION_SOUND_UNAVAILABLE");

    private void Play(string alias, string logKey)
    {
        try
        {
            if (!PlaySound(alias, IntPtr.Zero, SndAlias | SndAsync | SndNoDefault))
                SystemSounds.Asterisk.Play();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "{Key} alias={Alias}", logKey, alias);
        }
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(string pszSound, IntPtr hmod, uint fdwSound);
}
