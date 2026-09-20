using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// STRUKTUR QAPISI — hesabın parolu YAZILAN sütun ilə OXUNAN sütun eyni olmalıdır.
///
/// <para>
/// <b>Nə sınmışdı:</b> İlk-Quraşdırma sihirbazı CEO-nun parol hash-ını
/// <c>pin_hash</c> sütununa yazırdı, login yolu isə <c>password_hash</c>-ı oxuyur.
/// Nəticə: sihirbazın yaratdığı hesab üçün <c>password_hash</c> NULL qalır və giriş
/// HƏMİŞƏ rədd edilir — parol nə yazılsa da.
/// </para>
///
/// <para>
/// <b>Niyə tapmaq bu qədər çətin oldu:</b> login `storedHash is null` halını «parol
/// səhvdir» ilə EYNİ <c>BAD_PASSWORD</c> sətri kimi jurnala yazırdı. Yəni simptom
/// «parolu səhv yazırsan» kimi görünürdü, əslində isə saxlanılmış parol ümumiyyətlə
/// yox idi. Diaqnoz saatlarla pepper/hash istiqamətində getdi.
/// </para>
///
/// <para>
/// İki sütun QƏSDƏN ayrıdır: <c>password_hash</c> masaüstü girişi, <c>pin_hash</c> isə
/// kiosk PIN-i (öz lockout sahələri ilə). Parolu <c>pin_hash</c>-a yazmaq onu həm də
/// kiosk PIN-i kimi etibarlı edərdi.
/// </para>
///
/// <para>
/// Mətn skanı seçildi, çünki sınığın forması məhz «SQL-də başqa sütun adı»dır — onu
/// tutmaq üçün canlı DB lazım deyil və test bağlantısız CI-də də işləyir.
/// </para>
/// </summary>
public sealed class PasswordColumnContractTests
{
    private const string CreateFile =
        @"src\KompasOS.Infrastructure\Database\SupabaseFirstRunSetupStores.cs";
    private const string LoginFile =
        @"src\KompasOS.Infrastructure\Security\Argon2PasswordAuthenticator.cs";

    [Fact]
    public void Sihirbaz_parolu_password_hash_sutununa_yazir()
    {
        var sql = ReadFile(CreateFile);

        Assert.Contains("password_hash", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Sihirbazin_INSERT_i_pin_hash_a_YAZMIR()
    {
        // Kök sınıq məhz bu idi. `pin_hash` sözü şərhlərdə (izah kimi) keçə bilər,
        // ona görə yoxlama INSERT-in SÜTUN SİYAHISINA baxır, bütün fayla yox.
        var src = ReadFile(CreateFile);
        var insert = Regex.Match(src,
            @"INSERT INTO kompasos\.employees\s*\((?<cols>[^)]*)\)",
            RegexOptions.Singleline);

        Assert.True(insert.Success, "employees INSERT-i tapılmadı — fayl forması dəyişib.");

        var cols = insert.Groups["cols"].Value;
        Assert.Contains("password_hash", cols, StringComparison.Ordinal);
        Assert.DoesNotContain("pin_hash", cols, StringComparison.Ordinal);
    }

    [Fact]
    public void Login_eyni_sutunu_oxuyur()
    {
        var src = ReadFile(LoginFile);

        // SELECT-də `e.password_hash` gözlənilir.
        Assert.Contains("password_hash", src, StringComparison.Ordinal);
        Assert.DoesNotContain("e.pin_hash", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Parolsuz_hesab_parol_sehvinden_AYRILIR()
    {
        // Jurnal iki halı ayırd etməlidir, əks halda növbəti dəfə də diaqnoz yanlış
        // istiqamətə gedər. İstifadəçiyə göstərilən mətn isə ÜMUMİ qalmalıdır
        // (hesab-sayımı hücumu) — bu test yalnız JURNAL açarını yoxlayır.
        var src = ReadFile(LoginFile);

        Assert.Contains("NO_PASSWORD_SET", src, StringComparison.Ordinal);
        Assert.Contains("UNKNOWN_ACCOUNT", src, StringComparison.Ordinal);
        Assert.Contains("BAD_PASSWORD", src, StringComparison.Ordinal);
    }

    private static string ReadFile(string relative) =>
        File.ReadAllText(Path.Combine(RepoRoot(), relative), Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
