using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-11 — produksiya DI qrafında fail-open in-memory stub-ların qalmadığını yoxlayır.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseEmployeeRepository</c> tam yazılmışdı, lakin
/// <c>App.xaml.cs</c> hələ <c>InMemoryEmployeeRepository</c>-ni (boş
/// <c>ConcurrentDictionary</c>) qeydiyyata alırdı. Nəticədə <c>UserManagementUseCase</c>,
/// <c>BulkOperationsUseCase</c>, <c>PerformanceReviewsUseCase</c> və
/// <c>DashboardLayoutUseCase</c> produksiyada heç vaxt real işçi tapmırdı: yeni işçi
/// yaradılır, proses bağlananda itir; mövcud işçi isə sükutla «yoxdur» qoluna düşürdü.
/// </para>
///
/// <para>
/// <b>Niyə mənbə taraması, konteyner qurmaq deyil:</b> <c>App.xaml.cs</c>-in
/// <c>ConfigureServices</c>-i WPF <c>Application</c> nümunəsinin içindədir və test host-unda
/// qurulmur. Yoxlanılan invariant isə qeydiyyat SƏTRİNİN özüdür — mətn taraması onu birbaşa
/// və dayanıqlı şəkildə kilidləyir. (DI qrafının HƏQİQƏTƏN həll olunması ayrıca
/// <see cref="DriveDependencyInjectionTests"/> naxışı ilə yoxlanılır.)
/// </para>
///
/// <para>
/// <b>Niyə ümumi qadağa, tək sətir deyil:</b> bu bir sinif səhvdir — «impl yazıldı, DI
/// unuduldu». Siyahı genişlənəndə (növbəti fail-open stub) test onu da tutur.
/// </para>
/// </summary>
public class ProductionRepositoryRegistrationTests
{
    /// <summary>
    /// Produksiya konteynerində QEYDİYYATDAN KEÇMƏMƏLİ olan fail-open stub-lar.
    /// Yeni stub əlavə edilirsə (müvəqqəti də olsa) bura yazılmalı və səbəbi
    /// commit mesajında göstərilməlidir.
    /// </summary>
    private static readonly string[] ForbiddenRegistrations =
    {
        "InMemoryEmployeeRepository",
        // Y-42 — HƏMİŞƏ `null` qaytarırdı: avtomatik yeniləmə heç vaxt bir yenilik görmürdü.
        // Sinif hələ mövcuddur (pentest testlərində qoşqu kimi işlənir), lakin PRODUKSİYA
        // qrafına qayıtmamalıdır.
        "InMemoryUpdateManifestStore",
        // Y-06 — proses yaddaşındakı sessiya: çoxterminallı mühitdə uzaqdan ləğv mümkün deyil.
        "InMemorySessionManager",
        // Y-63 — boş whitelist: `IsMasterActorAsync` həmişə false, panel heç vaxt açılmır.
        "InMemoryMasterAuthGuard",
        // Y-10 — üz vəziyyəti RAM-da: etalon vektor heç yerə yazılmırdı (heç kim qeydiyyatlı
        // sayılmırdı) və uyğunsuzluq sayğacı/kilid müddəti proses yenidən başlayanda
        // sıfırlanırdı — yəni kilidi aşmaq üçün tətbiqi bağlayıb açmaq kifayət idi.
        "InMemoryFaceState",
    };

    private static string AppSourcePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "App.xaml.cs");
    }

    /// <summary>Şərhdə adı çəkilən stub testi yalandan sındırmasın — yalnız İCRA OLUNAN sətirlər.</summary>
    private static string ExecutableSource()
    {
        var lines = File.ReadAllLines(AppSourcePath());
        var sb = new System.Text.StringBuilder();
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
            if (trimmed.StartsWith("///", StringComparison.Ordinal)) continue;
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    [Fact]
    public void Employee_repository_is_registered_to_the_real_postgres_adapter()
    {
        var source = ExecutableSource();

        Assert.Matches(
            new Regex(@"AddSingleton<\s*[\w\.]*IEmployeeRepository\s*,\s*[\w\.]*SupabaseEmployeeRepository\s*>",
                RegexOptions.Singleline),
            source);
    }

    [Fact]
    public void No_fail_open_in_memory_stub_is_registered_in_production()
    {
        var source = ExecutableSource();

        foreach (var forbidden in ForbiddenRegistrations)
            Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
    }

    /// <summary>Tarama boş qayıtsa hər iki test yalan yerə «keçərdi» — fayl doludurmu?</summary>
    [Fact]
    public void App_source_is_actually_read()
    {
        var source = ExecutableSource();

        Assert.Contains("AddSingleton", source, StringComparison.Ordinal);
        Assert.True(source.Length > 10_000, $"App.xaml.cs gözlənildiyindən qısadır: {source.Length} simvol");
    }
}
