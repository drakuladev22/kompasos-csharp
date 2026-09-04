using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// HEÇ BİR ViewModel <c>ScopeTenantId</c>-ni sabit <c>Guid.Empty</c> ilə elan etməməlidir.
///
/// <para>
/// <b>Nə baş vermişdi:</b> 26 ViewModel-dən 24-ü belə yazılmışdı:
/// <code>public Guid ScopeTenantId { get; set; } = Guid.Empty;</code>
/// və dəyəri HEÇ YERDƏ təyin edilmirdi — nə <c>App.xaml.cs</c>-də, nə naviqasiyada.
/// Yəni həmin 24 ekran login-dən ASILI OLMAYARAQ boş GUID-li «şirkətə» sorğu göndərirdi:
/// oxu yolları həmişə boş nəticə qaytarır, yazı yolları isə sətri heç bir şirkətə aid
/// olmayan tenant altında yaradırdı.
/// </para>
///
/// <para>
/// <b>Niyə uzun müddət görünmədi:</b> səhv istisna ATMIR. İstifadəçi «xəta» yox,
/// «məlumat yoxdur» görür — bu isə yeni quraşdırmada tamamilə normal görünür.
/// Eyni səhv əvvəl <c>CatalogManagementViewModel</c>-də tapılıb düzəldilmişdi, lakin
/// düzəliş yalnız HƏMİN faylda qalmışdı; qalan 24-ü olduğu kimi davam edirdi.
/// Məhz buna görə yoxlama fayl-fayl deyil, BÜTÜN ViewModel-lər üzrə aparılır.
/// </para>
///
/// <para>
/// Doğru naxış (<c>_actor</c> — <c>ICurrentActorContext</c>):
/// <code>
/// private Guid? _scopeTenantIdOverride;
/// public Guid ScopeTenantId
/// {
///     get => _scopeTenantIdOverride ?? _actor.CurrentScope.TenantId;
///     set => _scopeTenantIdOverride = value;   // yalnız test/debug
/// }
/// </code>
/// </para>
/// </summary>
public class ScopeTenantIdSourceTests
{
    [Fact]
    public void No_ViewModel_Declares_ScopeTenantId_As_A_Constant_Empty_Guid()
    {
        var offenders = new List<string>();

        foreach (var file in ViewModelFiles())
        {
            var text = File.ReadAllText(file);

            // Avto-property + `Guid.Empty` defolt: dəyər heç vaxt login-dən gəlmir.
            foreach (Match m in Regex.Matches(
                         text, @"ScopeTenantId\s*\{\s*get;\s*set;\s*\}\s*=\s*Guid\.Empty\s*;"))
            {
                var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line}");
            }
        }

        Assert.True(offenders.Count == 0,
            "ScopeTenantId sabit `Guid.Empty` ilə elan olunub — ekran login-dən asılı olmayaraq "
            + "boş şirkətə sorğu göndərəcək və həmişə boş görünəcək. Hesablanan xassəyə keçir "
            + "(bax bu testin başlığındakı naxış).\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// <c>ScopeTenantId</c> elan edən HƏR ViewModel <see cref="Services.ICurrentActorContext"/>
    /// sahəsi daşımalıdır — əks halda tenant-i öyrənməyin yolu yoxdur və xassə istər-istəməz
    /// yenidən sabitə çevrilər.
    /// </summary>
    [Fact]
    public void Every_ViewModel_With_ScopeTenantId_Can_Reach_The_Current_Actor()
    {
        var offenders = new List<string>();

        foreach (var file in ViewModelFiles())
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("ScopeTenantId")) continue;

            if (!Regex.IsMatch(text, @"readonly\s+ICurrentActorContext\s+\w+\s*;"))
                offenders.Add(Path.GetFileName(file));
        }

        Assert.True(offenders.Count == 0,
            "ScopeTenantId var, amma `ICurrentActorContext` sahəsi yoxdur — tenant-i "
            + "login-dən oxumaq mümkün deyil.\n  " + string.Join("\n  ", offenders));
    }

    private static IEnumerable<string> ViewModelFiles()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        var vms = Path.Combine(dir!, "src", "KompasOS.UI", "ViewModels");
        return Directory.EnumerateFiles(vms, "*.cs", SearchOption.AllDirectories);
    }
}
