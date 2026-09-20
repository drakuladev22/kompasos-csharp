using System;
using System.IO;
using System.Text;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SESSİYA <c>search_path</c>-ı — köhnə, sxemsiz yazılmış DB funksiyaları üçün.
///
/// <para>
/// <b>Nə sınmışdı:</b> Python dövrünün quraşdırıcısı ilə qurulmuş bazalarda
/// <c>kompasos.license_tenants</c> üzərində onlarla seed trigger-i var və onların
/// funksiyalarında <c>SET search_path</c> bəndi YOXDUR; gövdə isə cədvəllərə SXEMSİZ
/// müraciət edir (<c>system_limits</c>). Supabase pooler-də defolt <c>search_path</c>
/// <c>"$user", public</c>-dir — <c>kompasos</c> orada yoxdur. Nəticədə İlk-Quraşdırma
/// sihirbazı tenant sətrini yazanda trigger atəşlənir və bütün əməliyyat
/// <c>42P01: relation "system_limits" does not exist</c> ilə dayanır: müştəri ilk
/// hesabını ümumiyyətlə yarada bilmir.
/// </para>
///
/// <para>
/// <b>Niyə mətn yoxlaması:</b> davranışın özü canlı Postgres tələb edir, LAKİN sınıq
/// formasına görə mətn səviyyəsində tutulur — sətir ya var, ya yox. Testin əsl işi
/// REQRESSİYADIR: kimsə GUC blokunu redaktə edib bu sətri düşürsə, köhnə bazalarda
/// quraşdırma yenidən sınardı və səbəb yenə gizli qalardı.
/// </para>
/// </summary>
public sealed class SessionSearchPathTests
{
    [Fact]
    public void Sessiya_search_path_i_qurur()
    {
        Assert.Contains("search_path", TenantScopedNpgsqlSession.SearchPathFragment, StringComparison.Ordinal);
        Assert.Contains("kompasos", TenantScopedNpgsqlSession.SearchPathFragment, StringComparison.Ordinal);
    }

    [Fact]
    public void Kompasos_public_den_ONCE_gelir()
    {
        // Eyni adlı cədvəl hər iki sxemdə varsa (məs. `support_tickets` həm `kompasos`,
        // həm `vendor`/`public` tərəfdə görünə bilir), tətbiqin nəzərdə tutduğu `kompasos`
        // qalib gəlməlidir. Sıra tərsinə çevrilsə, köhnə funksiyalar SƏHV cədvələ yazardı —
        // xəta vermədən.
        var s = TenantScopedNpgsqlSession.SearchPathFragment;
        var k = s.IndexOf("kompasos", StringComparison.Ordinal);
        var p = s.IndexOf("public", StringComparison.Ordinal);

        Assert.True(k >= 0 && p >= 0, "hər iki sxem adı gözlənilir");
        Assert.True(k < p, "`kompasos` `public`-dən ÖNCƏ olmalıdır.");
    }

    [Fact]
    public void Her_IKI_scope_yolunda_qurulur()
    {
        // Root (vendor) və adi tenant yolları AYRI `set_config` çağırışlarıdır. Yalnız
        // birinə əlavə etsəydik, digər yolda köhnə trigger-lər yenə sınardı — özü də
        // yalnız müəyyən rol altında, yəni səbəbi tapmaq qat-qat çətin olardı.
        var src = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.Infrastructure", "Database",
                         "TenantScopedNpgsqlSession.cs"),
            Encoding.UTF8);

        // `SearchPathFragment` təyin olunduğu yer + iki istifadə = 3.
        var uses = CountOccurrences(src, "SearchPathFragment");
        Assert.True(uses >= 3,
            $"`SearchPathFragment` {uses} dəfə keçir — hər iki scope yolunda istifadə gözlənilir "
            + "(Root və adi tenant).");
    }

    [Fact]
    public void Set_config_formasi_qonsu_GUC_larla_eynidir()
    {
        // `SET search_path = ...` ayrıca əmr olardı və əlavə bir gediş tələb edərdi;
        // `set_config(..., false)` qonşu GUC-larla EYNİ çağırışa girir.
        Assert.Contains("set_config(", TenantScopedNpgsqlSession.SearchPathFragment, StringComparison.Ordinal);
        Assert.Contains("false", TenantScopedNpgsqlSession.SearchPathFragment, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var n = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal);
             i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            n++;
        return n;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
