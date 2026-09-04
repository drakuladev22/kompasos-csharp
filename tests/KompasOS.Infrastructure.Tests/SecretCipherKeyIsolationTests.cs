using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using KompasOS.Infrastructure.Security;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SecretCipher"/> master açar keşinin İZOLYASİYASI.
///
/// <para>
/// <b>BUG:</b> keş <c>static byte[]? _cachedKey</c> idi, açar YOLU isə nüsxəyə aid.
/// Fərqli açar faylı ilə qurulmuş iki nüsxə eyni açarı paylaşırdı — birincisi hansı
/// açarı yüklədisə, ikincisi öz faylına baxmadan onu işlədirdi. Nəticə: açar rotasiyasında
/// və ya test/istehsalat qarışığında sirr YANLIŞ açarla deşifrə edilirdi.
/// </para>
///
/// <para>
/// Testlər DPAPI-dən istifadə edir (<see cref="ProtectedData"/>, LocalMachine scope), ona görə
/// yalnız Windows-da mənalıdır — başqa platformada erkən qayıdır.
/// </para>
/// </summary>
public class SecretCipherKeyIsolationTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "kompasos-secret-test-" + Guid.NewGuid().ToString("N"));

    public SecretCipherKeyIsolationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* təmizlik testi sındırmamalıdır */ }
    }

    private static bool OnWindows => OperatingSystem.IsWindows();

    private string KeyPath(string name) => Path.Combine(_root, name + ".key");

    [SupportedOSPlatform("windows")]
    [Fact]
    public void Two_Cipher_Instances_With_Different_Key_Files_Do_Not_Share_A_Key()
    {
        if (!OnWindows) return;

        var a = new SecretCipher(KeyPath("alfa"));
        var b = new SecretCipher(KeyPath("beta"));

        // Hər ikisi öz faylını yaradır — açarlar FƏRQLİ olmalıdır.
        var cipherFromA = a.Encrypt("gizli-mətn");

        // Köhnə davranışda `b` `a`-nın keşlənmiş açarını götürüb bunu UĞURLA deşifrə edərdi.
        // Düzgün davranışda `b`-nin açarı başqadır → GCM tag yoxlaması sınır.
        Assert.ThrowsAny<CryptographicException>(() => b.Decrypt(cipherFromA));
    }

    [SupportedOSPlatform("windows")]
    [Fact]
    public void Same_Key_File_Round_Trips_Across_Instances()
    {
        if (!OnWindows) return;

        var path = KeyPath("ortaq");
        var writer = new SecretCipher(path);
        var reader = new SecretCipher(path);   // AYRI nüsxə, EYNİ fayl

        var blob = writer.Encrypt("KompasOS — ə ş ğ ı ö ü ç");
        Assert.Equal("KompasOS — ə ş ğ ı ö ü ç", reader.Decrypt(blob));
    }

    [SupportedOSPlatform("windows")]
    [Fact]
    public void Relative_And_Absolute_Paths_Resolve_To_The_Same_Cache_Entry()
    {
        if (!OnWindows) return;

        var path = KeyPath("normallasma");
        // Eyni fayl, «..\» keçidi ilə yazılmış ikinci forma.
        var indirect = Path.Combine(_root, "alt", "..", "normallasma.key");
        Directory.CreateDirectory(Path.Combine(_root, "alt"));

        var direct = new SecretCipher(path);
        var viaDots = new SecretCipher(indirect);

        var blob = direct.Encrypt("eyni-fayl");
        // Normallaşdırma olmasaydı ikinci nüsxə ayrı keş sətri qurub YENİ açar yaradar,
        // köhnə açarla şifrələnmiş sirri isə oxuya bilməzdi.
        Assert.Equal("eyni-fayl", viaDots.Decrypt(blob));
    }

    [SupportedOSPlatform("windows")]
    [Fact]
    public void Binary_Round_Trip_Honours_The_Aad_Context()
    {
        if (!OnWindows) return;

        var cipher = new SecretCipher(KeyPath("ikili"));
        var payload = RandomNumberGenerator.GetBytes(4096);

        var blob = cipher.EncryptBytes(payload, "evidence_upload:42");
        Assert.Equal(payload, cipher.DecryptBytes(blob, "evidence_upload:42"));

        // Spool faylı BAŞQA sətrin altına köçürülsə deşifrə sınmalıdır — sükutla
        // «başqa şəklin baytı» sübut kimi qəbul edilə bilməz.
        Assert.ThrowsAny<CryptographicException>(() => cipher.DecryptBytes(blob, "evidence_upload:43"));
    }
}
