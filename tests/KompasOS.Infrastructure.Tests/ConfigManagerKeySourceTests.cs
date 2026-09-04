using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / K-07 — <c>kompasos.config</c> açarı artıq <c>MachineGuid</c>-dən TÖRƏMİR.
///
/// <para>
/// <b>Nə sınanır:</b>
/// <list type="number">
/// <item>köhnə (v1) machine-key faylı OXUNMAĞA davam edir — istifadəçinin işlək
/// quraşdırması itmir;</item>
/// <item>oxunduqdan sonra fayl DƏRHAL v2-yə köçürülür və artıq machine-key ilə açılmır
/// (yəni <c>MachineGuid</c> bilən aşağı səlahiyyətli istifadəçi onu deşifrə edə bilmir);</item>
/// <item>v2 faylı açar faylı olmadan sükutla «boş konfiqurasiya» vermir — AÇIQ istisna atır
/// (əks halda proqram onboarding-ə düşüb istifadəçinin bağlantısını «itirərdi»);</item>
/// <item>açar faylı OXU yolunda YARADILMIR (yaradılsaydı mövcud şifrəli fayl əbədi
/// oxunmaz olardı).</item>
/// </list>
/// </para>
/// </summary>
public sealed class ConfigManagerKeySourceTests : IDisposable
{
    private const string LegacyPassword = "kompasos::TEST-MACHINE-GUID";

    private readonly string _dir;
    private readonly string _path;
    private readonly string _keyPath;

    public ConfigManagerKeySourceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-config-key-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "kompasos.config");
        _keyPath = Path.Combine(_dir, "kompasos.config.key");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* nothing */ }
    }

    [Fact]
    public async Task Kohne_v1_Fayl_Oxunur_Ve_Melumat_Itmir()
    {
        WriteLegacyConfig("postgres://legacy", pepper: "pepper-v1");

        var mgr = new ConfigManager(_path, LegacyPassword, _keyPath);
        var loaded = await mgr.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal("postgres://legacy", loaded!.PostgresDsn);
        Assert.Equal("pepper-v1", loaded.HashPepper);
    }

    [Fact]
    public async Task Kohne_v1_Fayl_Oxunandan_Sonra_v2_Formatina_Kocurulur()
    {
        WriteLegacyConfig("postgres://legacy", pepper: "pepper-v1");
        Assert.Equal(ConfigManager.LegacyFormatVersion, File.ReadAllBytes(_path)[0]);

        var mgr = new ConfigManager(_path, LegacyPassword, _keyPath);
        await mgr.LoadAsync();

        // Fayl versiyası dəyişdi VƏ DPAPI açar faylı yarandı.
        Assert.Equal(ConfigManager.FormatVersion, File.ReadAllBytes(_path)[0]);
        Assert.True(File.Exists(_keyPath));

        // Miqrasiyadan sonra da eyni məzmun oxunur (bu dəfə artıq yeni açarla).
        var reloaded = await new ConfigManager(_path, LegacyPassword, _keyPath).LoadAsync();
        Assert.Equal("postgres://legacy", reloaded!.PostgresDsn);
    }

    [Fact]
    public async Task Miqrasiyadan_Sonra_MachineGuid_Ile_Desifre_MUMKUN_DEYIL()
    {
        // K-07-nin ƏSAS iddiası: `MachineGuid`-i oxuya bilən lokal istifadəçi artıq faylı
        // aça bilmir. Köhnə açarla deşifrə cəhdi AES-GCM tag yoxlamasında dayanmalıdır.
        WriteLegacyConfig("postgres://legacy", pepper: "pepper-v1");
        await new ConfigManager(_path, LegacyPassword, _keyPath).LoadAsync();

        var blob = File.ReadAllBytes(_path);
        // `AuthenticationTagMismatchException` — `CryptographicException`-ın alt tipidir:
        // açar uyğun gəlmir, deməli deşifrə TAG mərhələsində dayanır.
        Assert.ThrowsAny<CryptographicException>(() => DecryptWithLegacyKey(blob, LegacyPassword));
    }

    [Fact]
    public async Task Acar_Fayli_Yoxdursa_v2_Sukutla_Bos_Konfiqurasiya_Qaytarmir()
    {
        var mgr = new ConfigManager(_path, LegacyPassword, _keyPath);
        await mgr.SaveAsync(Config("postgres://new"));
        File.Delete(_keyPath);
        ConfigMasterKey.ResetCacheForTests();

        // `null` QAYTARILMIR (o, «config yoxdur» → onboarding demək olardı) — açıq istisna.
        var ex = await Assert.ThrowsAsync<ConfigKeyUnavailableException>(() => mgr.LoadAsync());
        Assert.Contains(_keyPath, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Oxu_Yolu_Acar_YARATMIR()
    {
        // Oxuda açar yaratmaq ƏN TƏHLÜKƏLİ variantdır: təzə açar mövcud şifrəli faylı
        // əbədi oxunmaz edərdi, üstəlik xəta VERMƏDƏN.
        var mgr = new ConfigManager(_path, LegacyPassword, _keyPath);
        await mgr.SaveAsync(Config("postgres://new"));
        File.Delete(_keyPath);
        ConfigMasterKey.ResetCacheForTests();

        await Assert.ThrowsAsync<ConfigKeyUnavailableException>(() => mgr.LoadAsync());
        Assert.False(File.Exists(_keyPath));
    }

    [Fact]
    public async Task Yeni_Yazi_HEMISE_v2_Formatindadir_Ve_Acar_Fayli_Diskde_Duz_Deyil()
    {
        var mgr = new ConfigManager(_path, LegacyPassword, _keyPath);
        await mgr.SaveAsync(Config("postgres://new"));

        Assert.Equal(ConfigManager.FormatVersion, File.ReadAllBytes(_path)[0]);

        // Açar faylı DPAPI zərfidir — 32 baytlıq xam açar DEYİL. (DPAPI blobu həmişə
        // xeyli uzundur; xam açar yazılsaydı fayl dəqiq 32 bayt olardı.)
        var wrapped = File.ReadAllBytes(_keyPath);
        Assert.True(wrapped.Length > 32, $"Açar faylı xam görünür ({wrapped.Length} bayt) — DPAPI zərfi gözlənilir.");
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    /// <summary>KÖHNƏ (v1) formatı — <c>PBKDF2(machineKey, "kompasos-v1", 200k)</c>.</summary>
    private void WriteLegacyConfig(string dsn, string pepper)
    {
        var json = JsonSerializer.Serialize(Config(dsn) with { HashPepper = pepper });
        var plaintext = Encoding.UTF8.GetBytes(json);
        var key = LegacyKey(LegacyPassword);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plaintext, cipher, tag);

        var blob = new byte[1 + 12 + 16 + cipher.Length];
        blob[0] = ConfigManager.LegacyFormatVersion;
        Array.Copy(nonce, 0, blob, 1, 12);
        Array.Copy(tag, 0, blob, 13, 16);
        Array.Copy(cipher, 0, blob, 29, cipher.Length);
        File.WriteAllBytes(_path, blob);
    }

    private static void DecryptWithLegacyKey(byte[] blob, string password)
    {
        var nonce = new byte[12];
        Array.Copy(blob, 1, nonce, 0, 12);
        var tag = new byte[16];
        Array.Copy(blob, 13, tag, 0, 16);
        var cipher = new byte[blob.Length - 29];
        Array.Copy(blob, 29, cipher, 0, cipher.Length);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(LegacyKey(password), 16);
        aes.Decrypt(nonce, cipher, tag, plain);
    }

    private static byte[] LegacyKey(string password)
    {
        using var kdf = new Rfc2898DeriveBytes(
            password, Encoding.UTF8.GetBytes("kompasos-v1"), 200_000, HashAlgorithmName.SHA256);
        return kdf.GetBytes(32);
    }

    private static KompasConfig Config(string dsn) => new(
        PostgresDsn: dsn,
        TenantSupabaseUrl: null,
        TenantSupabaseAnonKey: null,
        VendorSupabaseUrl: null,
        VendorSupabaseAnonKey: null,
        DeviceUuid: "test-device");
}
