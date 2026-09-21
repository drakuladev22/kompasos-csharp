using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// DÜYMƏ AUDİTİNİ MODAL PƏNCƏRƏDƏN QORUYUR.
///
/// <para>
/// <b>Nə sınmışdı (ilk qaçış, 2026-09-21).</b> Audit «Şəxsi kabinet» ekranında ilişdi.
/// Səbəb: «Şəkli dəyiş» düyməsi <c>OpenFileDialog</c> açır — NATIVE modal pəncərə.
/// İnsan olmadan o, əbədi açıq qalır və UI axınını tamamilə dondurur. 40 dəqiqəlik
/// gəzinti 7-ci ekranda dayandı.
/// </para>
///
/// <para>
/// <b>Niyə WPF hook-u kifayət etmir:</b> <c>OpenFileDialog</c> WPF <c>Window</c> DEYİL,
/// Win32 dialoqudur (sinif <c>#32770</c>). <c>EventManager</c> class handler-i onu
/// görmür. Həmçinin dialoq öz mesaj dövrəsini işə salır, yəni UI axınında qurulmuş
/// hər hansı taymer/kod ONDAN SONRA işləyəcək — heç vaxt.
/// </para>
///
/// <para>
/// <b>Həll:</b> AYRI axın. O, UI-dan asılı deyil və modal dövrə işləyərkən də saat
/// vurur: prosesin əsas pəncərədən BAŞQA görünən üst-səviyyə pəncərəsini tapıb
/// <c>WM_CLOSE</c> göndərir. Fayl seçicisi «ləğv» kimi bağlanır, WPF dialoqu isə adi
/// bağlanma yolundan keçir.
/// </para>
///
/// <para>
/// <b>Yalnız audit rejimində.</b> Produksiyada belə bir şey işləsəydi istifadəçinin
/// açdığı dialoqu qapadardı — ona görə yalnız <c>--press-buttons</c> ilə qurulur.
/// </para>
/// </summary>
public sealed class ModalWatchdog : IDisposable
{
    private const int WmClose = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr param);

    private readonly Thread _thread;
    private readonly CancellationTokenSource _stop = new();
    private readonly IntPtr _mainWindow;
    private int _closed;

    /// <summary>Bağlanmış modal pəncərə sayı — hesabatda «neçə dialoq tutuldu».</summary>
    public int ClosedCount => Volatile.Read(ref _closed);

    public ModalWatchdog(IntPtr mainWindow)
    {
        _mainWindow = mainWindow;
        _thread = new Thread(Loop) { IsBackground = true, Name = "kompasos-modal-watchdog" };
        _thread.Start();
    }

    private void Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            // 1.5 saniyə: insan gözü ilə görünməyəcək qədər tez, lakin ekranın öz
            // açılışını kəsməyəcək qədər gec.
            if (_stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1.5))) return;

            try { CloseStrayDialogs(); }
            catch (Exception) { /* nəzarətçi heç vaxt qaçışı dayandırmır */ }
        }
    }

    private void CloseStrayDialogs()
    {
        var ownPid = (uint)Environment.ProcessId;
        var targets = new List<IntPtr>();

        EnumWindows((window, _) =>
        {
            if (window == _mainWindow) return true;
            if (!IsWindowVisible(window)) return true;

            GetWindowThreadProcessId(window, out var pid);
            if (pid != ownPid) return true;

            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            var className = name.ToString();

            // `#32770` — Win32 dialoq sinfi (fayl seçicisi, mesaj qutusu).
            // `HwndWrapper[...]` — WPF pəncərəsi.
            if (className == "#32770" || className.StartsWith("HwndWrapper", StringComparison.Ordinal))
                targets.Add(window);

            return true;
        }, IntPtr.Zero);

        foreach (var target in targets)
        {
            PostMessage(target, WmClose, IntPtr.Zero, IntPtr.Zero);
            Interlocked.Increment(ref _closed);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(2));
        _stop.Dispose();
    }
}
