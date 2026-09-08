using System;
using System.IO;
using System.Text;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// STRUKTUR QAPISI — <c>app.user_id</c> GUC-u HƏR scope-lu sessiyada qurulur.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="TenantScopedNpgsqlSession"/> yalnız <c>app.tenant_id</c> və
/// <c>app.is_master</c> yazırdı. Sxem isə <c>app.user_id</c>-ni gözləyir: baza sxemindəki
/// audit köməkçiləri və 009 ilə gələn filiallar arası RLS siyasəti məhz ona baxır.
/// GUC yazılmadığı üçün <c>current_actor_store_id()</c> həmişə NULL qaytarardı və
/// <c>from_store_id = NULL</c> müqayisəsi NULL verərdi — nəticədə BRANCH söhbətləri
/// <b>heç kimə görünməzdi</b>. Siyasət fail-closed olduğu üçün heç bir xəta atılmazdı:
/// ekran boş qalar, səbəb isə görünməzdi. Yəni FAZA 2 miqrasiya tətbiq olunan anda ölü
/// doğulardı.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı:</b> GUC-un HƏQİQƏTƏN qurulduğunu canlı Postgres olmadan icra edib
/// yoxlamaq mümkün deyil, lakin qüsurun kökü sadə idi — çağırışda sətir YOX idi. Bu qapı
/// məhz onu tutur və bağlantısız işləyir.
/// </para>
/// </summary>
public class AmbientDbActorGucTests
{
    private static string SessionSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.Infrastructure",
                                         "Database", "TenantScopedNpgsqlSession.cs")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return File.ReadAllText(
            Path.Combine(dir!.FullName, "src", "KompasOS.Infrastructure", "Database",
                         "TenantScopedNpgsqlSession.cs"),
            Encoding.UTF8);
    }

    [Fact]
    public void Hər_iki_scope_qolunda_app_user_id_qurulur()
    {
        var src = SessionSource();

        // Root qolu VƏ adi tenant qolu — ikisi də ayrıca `set_config` çağırışıdır.
        var occurrences = src.Split(new[] { "set_config('app.user_id'" }, StringSplitOptions.None).Length - 1;
        Assert.True(occurrences >= 2,
            $"`app.user_id` yalnız {occurrences} qolda qurulur — Root və tenant qollarının "
            + "HƏR İKİSİ lazımdır, əks halda o qolda BRANCH söhbətləri görünməz qalır.");
    }

    [Fact]
    public void Ambient_aktor_mənbəyindən_oxunur()
    {
        // Sabit dəyər yazılsaydı GUC qurulardı, amma HƏMİŞƏ eyni (səhv) işçini göstərərdi.
        Assert.Contains("AmbientDbActor", SessionSource(), StringComparison.Ordinal);
    }

    [Fact]
    public void Aktor_təyin_olunur_və_təmizlənir()
    {
        var id = Guid.NewGuid();
        try
        {
            AmbientDbActor.Set(id);
            Assert.Equal(id, AmbientDbActor.Current);

            // Çıxışda MÜTLƏQ təmizlənməlidir — qalsaydı, növbəti istifadəçi əvvəlkinin
            // filial görünürlüyünü miras alardı.
            AmbientDbActor.Clear();
            Assert.Equal(Guid.Empty, AmbientDbActor.Current);
        }
        finally
        {
            AmbientDbActor.Clear();
        }
    }

    [Fact]
    public void Boş_aktor_təyinatı_təmizləmə_ilə_eynidir()
    {
        try
        {
            AmbientDbActor.Set(Guid.NewGuid());
            AmbientDbActor.Set(Guid.Empty);
            Assert.Equal(Guid.Empty, AmbientDbActor.Current);
        }
        finally
        {
            AmbientDbActor.Clear();
        }
    }
}
