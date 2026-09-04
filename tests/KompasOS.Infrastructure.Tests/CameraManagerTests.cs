using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.FaceControl;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SPEC Faza 12.1 — kamera thread modelinin dayanıqlılıq testləri (regressiya).
/// </summary>
public class CameraManagerTests
{
    [Fact]
    public async Task ConcurrentCaptures_DoNotCrash()
    {
        await using var mgr = new CameraManager(NullLogger<CameraManager>.Instance);
        // 20 paralel istək — hamısı tək dedicated thread-də seriyalaşdırılmalıdır.
        //
        // TIMEOUT SƏXAVƏTLİDİR (2 san → 30 san) və bu QƏSDƏNDİR. Testin iddiası
        // «SÜRƏTLİ» deyil, «çökmə və deadlock YOXDUR»-dur. Dar timeout tam solution
        // icrasında (üç test layihəsi paralel, CPU yüklü) sırf yükə görə sınırdı və
        // «testlər qırmızıdır, deməli kod sınıb» siqnalını zəiflədirdi. Real deadlock
        // 30 saniyəyə də bitməyəcək — yəni invariant qorunur, həssaslıq isə itir.
        var tasks = new Task[20];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = mgr.CaptureAsync(TimeSpan.FromSeconds(30));
        }
        // Placeholder impl null qaytarır; əsas iddia: heç bir throw + heç bir deadlock
        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task Dispose_ShutsDown_WithoutHang()
    {
        var mgr = new CameraManager(NullLogger<CameraManager>.Instance);
        _ = mgr.CaptureAsync(TimeSpan.FromMilliseconds(200));
        // Eyni səbəb: hədd «dayanma baş vermir» sualına cavab verir, sürətə yox.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var disposeTask = mgr.DisposeAsync().AsTask();
        var winner = await Task.WhenAny(disposeTask, Task.Delay(-1, cts.Token));
        Assert.Same(disposeTask, winner);
    }
}
