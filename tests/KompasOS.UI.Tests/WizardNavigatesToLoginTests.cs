using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace KompasOS.UI.Tests;

/// <summary>
/// SİHİRBAZ BİTƏNDƏN SONRA LOGIN EKRANI AÇILIR.
///
/// <para>
/// <b>Qüsur №1 — dead-end.</b> Quraşdırma bitəndə yalnız <c>IsCompleted = true</c>
/// qoyulurdu. Həmin xassə XAML-də ÜMUMİYYƏTLƏ istifadə olunmur, yəni ekran dəyişmirdi:
/// istifadəçi «Quraşdırma tamamlandı» yazısını görüb eyni sihirbazda qalırdı. Keçid
/// <c>SetupCompletedEvent</c> ilə nəzərdə tutulmuşdu, lakin həmin hadisənin heç bir
/// dinləyicisi yoxdur (<c>DOMAIN_EVENT_NO_HANDLER … sükutla itdi</c>).
/// </para>
///
/// <para>
/// <b>Qüsur №2 — düzəlişin ÖZÜ sınıq çıxdı.</b> İlk versiyada keçid şərti
/// <c>CompletionWarning</c> boş olmasına baxırdı. Həmin sahəyə isə MƏSLƏHƏT xarakterli
/// <c>SingleAdminWarning</c> («tək admin var, ən azı iki tövsiyə olunur») da düşür —
/// yəni NORMAL quraşdırmada (bir CEO, dəvətsiz) keçid yenə bloklanırdı və sihirbaz
/// yenə dead-end olurdu. İndi yalnız BLOKLAYICI səbəb (<c>_navigationBlockedReason</c>)
/// keçidi dayandırır; onu isə yeganə bir yer qoyur — şirkət kimliyi config-ə yazıla
/// bilməyəndə, çünki o halda hesabla giriş həqiqətən mümkün olmur.
/// </para>
///
/// <para>
/// Yoxlama mənbə mətnindədir: sınığın forması «şərt SƏHV sahəyə baxır»dır və onu
/// tutmaq üçün tam WPF qoşqusu (DI + use-case + 6 store) qurmağa dəyməz — o qoşqu
/// testin özünü kövrək edərdi, yoxladığı şey isə elə bu bir sətirdir.
/// </para>
/// </summary>
public class WizardNavigatesToLoginTests
{
    private const string VmFile =
        @"src\KompasOS.UI\ViewModels\Onboarding\FirstRunSetupWizardViewModel.cs";

    [Fact]
    public void Ugurdan_sonra_login_e_kecid_var()
    {
        var src = Read();

        Assert.Contains("NavigateTo(\"login\")", src, StringComparison.Ordinal);
        Assert.Contains("GoToLoginIfClean()", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Kecid_MESLEHET_xeberdarligi_ile_BLOKLANMIR()
    {
        // Qüsur №2 məhz bu idi. Şərt `CompletionWarning`-a baxsa, `SingleAdminWarning`
        // normal quraşdırmanı dead-end edir.
        var guard = ExtractMethod(Read(), "GoToLoginIfClean");

        Assert.DoesNotContain("CompletionWarning", guard, StringComparison.Ordinal);
        Assert.Contains("_navigationBlockedReason", guard, StringComparison.Ordinal);
    }

    [Fact]
    public void Bloklayici_sebeb_YALNIZ_tenant_yazisi_ugursuz_olanda_qoyulur()
    {
        // Bloklayıcı halların siyahısı BAĞLI qalmalıdır. Yeni bir yerdə
        // `_navigationBlockedReason` qoyulsa, bu test sınır və qərar yenidən
        // müzakirə olunur — əks halda keçid yavaş-yavaş yenə bloklanan olardı.
        var src = Read();
        var assignments = Regex.Matches(src, @"_navigationBlockedReason\s*=\s*""");

        Assert.Single(assignments);
    }

    [Fact]
    public void Artiq_qurulmus_sistemde_de_login_e_kecilir()
    {
        // `AlreadyCompleted` — sistem başqa cihazdan qurulub. İstifadəçini sihirbazda
        // saxlamağın mənası yoxdur; ona lazım olan Login-dir.
        var src = Read();
        var idx = src.IndexOf("SetupOutcome.AlreadyCompleted", StringComparison.Ordinal);
        Assert.True(idx > 0, "AlreadyCompleted qolu tapılmadı.");

        // Həmin qolun içində (növbəti `break`-ə qədər) keçid çağırışı olmalıdır.
        var branchEnd = src.IndexOf("break;", idx, StringComparison.Ordinal);
        var branch = src[idx..branchEnd];
        Assert.Contains("GoToLoginIfClean()", branch, StringComparison.Ordinal);
    }

    private static string ExtractMethod(string src, string name)
    {
        var start = src.IndexOf($"private void {name}()", StringComparison.Ordinal);
        Assert.True(start > 0, $"`{name}` tapılmadı.");

        // Metodun gövdəsi — sadə mötərizə sayğacı ilə.
        var open = src.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }

        throw new InvalidOperationException($"`{name}` gövdəsi bağlanmadı.");
    }

    private static string Read() =>
        File.ReadAllText(Path.Combine(RepoRoot(), VmFile), Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
