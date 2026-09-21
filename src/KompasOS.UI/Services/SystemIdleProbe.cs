using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// BÜTÜN Windows sessiyasındakı sonuncu istifadəçi hərəkətini izləyir və proqramın
/// hərəkətsizlik sayğacını sıfırlayır.
///
/// <para>
/// <b>Nə sınmışdı:</b> hərəkətsizlik YALNIZ <c>InputManager.PreProcessInput</c> ilə
/// ölçülürdü, yəni yalnız KompasOS pəncərəsinə düşən klik və düymə sayılırdı. Mağazada
/// satıcı iş vaxtının çoxunu 1C-də keçirir — KompasOS arxa planda açıq qalır. Həmin
/// adam kompüterin qarşısında oturub işlədiyi halda proqram onu «hərəkətsiz» sayıb
/// sessiyanı bağlayırdı. Yəni köhnə ölçü «adam getdi»ni yox, «bu pəncərəyə toxunmadı»nı
/// ölçürdü.
/// </para>
///
/// <para>
/// <b>Necə işləyir:</b> <c>GetLastInputInfo</c> Windows-un bütün sessiyası üzrə sonuncu
/// klaviatura/siçan hadisəsinin vaxtını verir. Beləliklə 1C-də yazmaq da hərəkət sayılır,
/// kompüterdən uzaqlaşmaq isə sayılmır — tələb olunan davranış məhz budur.
/// </para>
///
/// <para>
/// <b>Niyə yoxlama-əsaslı (polling), hadisə-əsaslı deyil:</b> qlobal klaviatura hook-u
/// (<c>WH_KEYBOARD_LL</c>) hər düyməni tutar — bu, başqa proqramlarda yazılan mətni də
/// görmək deməkdir və antivirus tərəfindən keylogger kimi qiymətləndirilir. Sayğac isə
/// yalnız «sonuncu hərəkət nə vaxt idi» rəqəmini oxuyur; heç bir məzmun görmür.
/// </para>
///
/// <para>
/// <b>Uğursuzluq halında SESSİYA BAĞLANMIR:</b> API xəta versə, proqram öz daxili
/// ölçüsü ilə davam edir (<c>InputManager</c> qalır). Fail-open qəsdəndir — sistem
/// sayğacının oxunmaması istifadəçini işindən ayırmaq üçün səbəb deyil.
/// </para>
/// </summary>
public sealed class SystemIdleProbe : IDisposable
{
    /// <summary>
    /// Yoxlama aralığı. 30 saniyə kifayətdir: hərəkətsizlik həddi dəqiqələrlə ölçülür,
    /// daha tez-tez yoxlamaq heç nə dəqiqləşdirmir, yalnız oyanma sayını artırır.
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly ISessionLifecycle _lifecycle;
    private readonly ILogger<SystemIdleProbe> _log;
    private readonly DispatcherTimer _timer;

    private uint _lastSeenTick;
    private bool _probeUnavailableLogged;

    public SystemIdleProbe(ISessionLifecycle lifecycle, ILogger<SystemIdleProbe> log)
    {
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = PollInterval,
        };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        _lastSeenTick = ReadLastInputTick() ?? 0;
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var tick = ReadLastInputTick();
        if (tick is not uint current) return;

        // Dəyər dəyişibsə, keçən aralıqda Windows-da hərəkət olub — sayğacı sıfırlayırıq.
        // Bərabərdirsə heç nə etmirik: proqramın öz taymeri hesablamağa davam edir.
        if (current == _lastSeenTick) return;

        _lastSeenTick = current;
        _lifecycle.NotifyActivity();
    }

    /// <summary>
    /// Sonuncu giriş hadisəsinin tick-i; oxuna bilməzsə <c>null</c> (bir dəfə loglanır).
    /// </summary>
    private uint? ReadLastInputTick()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (GetLastInputInfo(ref info)) return info.dwTime;

        if (!_probeUnavailableLogged)
        {
            _probeUnavailableLogged = true;
            _log.LogWarning(
                "SYSTEM_IDLE_PROBE_UNAVAILABLE — GetLastInputInfo oxunmadı. Hərəkətsizlik "
                + "yalnız proqram daxilindəki hərəkətə görə ölçüləcək.");
        }
        return null;
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
}
