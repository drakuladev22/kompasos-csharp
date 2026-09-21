using System;
using System.IO;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Kiosk;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// İSTİFADƏÇİ BAZANIN DAXİLİ MƏTNİNİ OXUMUR.
///
/// <para>
/// <b>Nə ölçüldü (QA qaçışı, 2026-09-22).</b> «Şəxsi kabinet»in elan kartı ekranda bunu
/// yazırdı: <c>Elanlar yüklənmədi: XX000: (EMAXCONNSESSION) max clients reached in session
/// mode - pool_size: 15</c>. Bu, ingiliscə baza daxili mətnidir — nə oxunur, nə də nə
/// etmək lazım olduğunu deyir.
/// </para>
///
/// <para>
/// <b>Siyasət onsuz da vardı</b> (<see cref="UserFacingError"/>: texniki istisna →
/// azərbaycanca ümumi mətn), lakin <c>EmployeeHomeDataLoader</c> onu YAN KEÇİRDİ və
/// <c>ex.Message</c>-i olduğu kimi göstərirdi — doqquz kartda. Qapı hər iki tərəfi tutur:
/// siyasətin özünü və onu yan keçən naxışı.
/// </para>
/// </summary>
public class UserFacingErrorDoesNotLeakDatabaseTextTests
{
    /// <summary>
    /// Pooler tükənməsi AYRICA haldır: nasazlıq deyil, keçici tıxac — doğru reaksiya
    /// təkrar cəhddir, ona görə ümumi «texniki xəta» mətni burada yanlış yönləndirir.
    /// </summary>
    [Theory]
    [InlineData("XX000: (EMAXCONNSESSION) max clients reached in session mode - pool_size: 15")]
    [InlineData("FATAL: sorry, too many clients already")]
    public void The_connection_limit_gets_its_own_actionable_message(string dbText)
    {
        var shown = UserFacingError.Describe(new InvalidOperationException(dbText));

        Assert.Equal(UserFacingError.ConnectionLimitAz, shown);
        Assert.DoesNotContain("EMAXCONNSESSION", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("pool_size", shown, StringComparison.Ordinal);
    }

    /// <summary>İngiliscə texniki mətn heç vaxt olduğu kimi göstərilmir.</summary>
    [Theory]
    [InlineData("relation \"kompasos.foo\" does not exist")]
    [InlineData("Object reference not set to an instance of an object.")]
    [InlineData("42501: new row violates row-level security policy")]
    public void English_technical_text_is_replaced(string dbText)
    {
        var shown = UserFacingError.Describe(new InvalidOperationException(dbText));

        Assert.Equal(UserFacingError.TechnicalFallbackAz, shown);
    }

    /// <summary>ÖZ mesajlarımız toxunulmadan keçir — qapı onları udmamalıdır.</summary>
    [Fact]
    public void Our_own_azerbaijani_messages_pass_through()
    {
        const string ours = "Bu işçi heç bir filiala bağlı deyil.";

        Assert.Equal(ours, UserFacingError.Describe(new InvalidOperationException(ours)));
    }

    /// <summary>
    /// KART YÜKLƏYİCİSİ SİYASƏTİ YAN KEÇMİR. Mətn skanı, çünki qüsur məhz «helper var,
    /// lakin çağırılmır» formasında idi — davranış testi yalnız çağırılan yolu görür.
    /// </summary>
    [Fact]
    public void The_card_loader_routes_errors_through_the_shared_policy()
    {
        var source = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "KompasOS.UI", "Services", "Kiosk", "EmployeeHomeDataLoader.cs"));

        var explain = source[source.IndexOf("private static string Explain(", StringComparison.Ordinal)..];
        explain = explain[..explain.IndexOf("};", StringComparison.Ordinal)];

        Assert.Contains("UserFacingError.Describe(ex)", explain, StringComparison.Ordinal);
        Assert.DoesNotContain("=> ex.Message", explain, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
