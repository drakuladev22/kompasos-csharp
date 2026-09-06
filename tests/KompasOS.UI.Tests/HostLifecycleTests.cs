using System;
using System.IO;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// <c>IHost</c>-un HƏM başladıldığını, HƏM dayandırıldığını sübut edir.
///
/// <para>
/// <b>NİYƏ BU TEST VAR.</b> Kod bazasında `Host.Build()` var idi, `StopAsync` var idi —
/// amma `StartAsync` YOX idi. Yəni proqram heç vaxt başlatmadığı hostu «nizamlı
/// dayandırırdı». <c>BackgroundService.ExecuteAsync</c>-i yalnız <c>IHost.StartAsync()</c>
/// işə saldığı üçün qeydiyyatdan keçmiş YEDDİ arxa-fon servisi prosesin ömrü boyu bir dəfə
/// də icra olunmurdu: offline bufer drenajı, NTP sinxronu, 1C sinxronu, illik məzuniyyət
/// provisioning-i, istisna aşkarlama, sübut yükləməsi.
/// </para>
///
/// <para>
/// <b>Niyə heç bir mövcud yoxlama tutmadı:</b> qüsur nə kompilyasiya xətası, nə runtime
/// istisnasıdır — sadəcə İCRA OLUNMAYAN kod. Build 0 xəbərdarlıq, 3060 test yaşıl.
/// Servislərin ÖZ testləri də yaşıl idi, çünki onlar sinfi birbaşa çağırırdı. Yeganə
/// əlamət DB-də olmayan sətirlərdir — müştəri bunu ilk ayın sonunda görür.
/// </para>
///
/// <para>
/// Yoxlama mətn üzərindədir (<c>NoOvalShapesTests</c> / <c>AsyncVoidHandlerGuardTests</c>
/// ilə eyni naxış): `App.OnStartup` DI konteynerini qurduğu üçün onu test prosesində
/// tam qaldırmaq WPF `Application` singleton-u tələb edərdi.
/// </para>
/// </summary>
public class HostLifecycleTests
{
    [Fact]
    public void App_Starts_The_Host_It_Later_Stops()
    {
        var source = File.ReadAllText(AppXamlCsPath());

        // Sanity: fayl doğru tapılıb?
        Assert.Contains(".Build();", source, StringComparison.Ordinal);

        var stops = source.Contains("_host.StopAsync", StringComparison.Ordinal);
        var starts = source.Contains("_host.StartAsync", StringComparison.Ordinal);

        Assert.True(
            starts,
            "App.xaml.cs `IHost`-u qurur, lakin `_host.StartAsync(...)` ÇAĞIRMIR — "
            + "bütün `BackgroundService`-lər (offline drenaj, NTP, 1C sinxronu, məzuniyyət "
            + "provisioning-i, istisna aşkarlama, sübut yükləməsi) heç vaxt icra olunmur.");

        Assert.True(
            !stops || starts,
            "`StopAsync` var, `StartAsync` yoxdur — başladılmamış host «nizamlı dayandırılır».");
    }

    private static string AppXamlCsPath()
    {
        var path = Path.Combine(RepoRoot(), "src", "KompasOS.UI", "App.xaml.cs");
        Assert.True(File.Exists(path), $"App.xaml.cs tapılmadı: {path}");
        return path;
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);

        Assert.NotNull(dir);
        return dir!;
    }
}
