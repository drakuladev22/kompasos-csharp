using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Senior review bənd 7 — <c>kompasos.config</c> ATOMİK yazılmalıdır.
/// <para>
/// ƏVVƏL: <c>File.WriteAllBytesAsync</c> birbaşa hədəf fayla yazırdı. Yazı ortasında
/// enerji kəsilməsi faylı yarımçıq qoyur, növbəti açılışda <c>LoadAsync</c>
/// <see cref="InvalidDataException"/> atır və tətbiq ÜMUMİYYƏTLƏ açılmır — DSN və PIN
/// pepper bərpasız İTİR.
/// </para>
/// </summary>
public sealed class ConfigManagerAtomicWriteTests : IDisposable
{
    private const string Password = "test-master-password";

    private readonly string _dir;
    private readonly string _path;

    /// <summary>
    /// K-07: açar artıq machine-key-dən TÖRƏMİR — DPAPI ilə qorunan ayrıca fayldadır.
    /// Test öz müvəqqəti açar faylını işlədir; defolt yol
    /// (<c>%LOCALAPPDATA%\KompasOS\kompasos.config.key</c>) istehsalat quraşdırmasınındır və
    /// test qaçışı ona toxunmamalıdır.
    /// </summary>
    private readonly string _keyPath;

    public ConfigManagerAtomicWriteTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-config-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "kompasos.config");
        _keyPath = Path.Combine(_dir, "kompasos.config.key");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* nothing */ }
    }

    [Fact]
    public async Task Save_Then_Load_Roundtrips()
    {
        var mgr = new ConfigManager(_path, Password, _keyPath);
        await mgr.SaveAsync(Config("dsn-v1"));

        var loaded = await mgr.LoadAsync();
        Assert.NotNull(loaded);
        Assert.Equal("dsn-v1", loaded!.PostgresDsn);
    }

    [Fact]
    public async Task Save_Leaves_No_Temp_File_Behind()
    {
        // Qalıq `.tmp` növbəti cəhdi çaşdıra və diski doldura bilər.
        var mgr = new ConfigManager(_path, Password, _keyPath);
        await mgr.SaveAsync(Config("dsn-v1"));

        Assert.False(File.Exists(_path + ".tmp"));
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task Overwrite_Keeps_Previous_Version_In_Backup()
    {
        // ATOMİKLİYİN İZİ: köhnə məzmun yerində KƏSİLMİR, `.bak`-a köçürülür — yəni
        // əvəzləmə anında diskdə tam köhnə və ya tam yeni fayl var, yarımçıq fayl YOX.
        var mgr = new ConfigManager(_path, Password, _keyPath);
        await mgr.SaveAsync(Config("dsn-v1"));
        await mgr.SaveAsync(Config("dsn-v2"));

        var loaded = await mgr.LoadAsync();
        Assert.Equal("dsn-v2", loaded!.PostgresDsn);

        var backupPath = _path + ".bak";
        Assert.True(File.Exists(backupPath));

        // Backup həqiqətən ƏVVƏLKİ tam (zədəsiz) nüsxədir — açılıb oxunur.
        var backupReader = new ConfigManager(backupPath, Password, _keyPath);
        var previous = await backupReader.LoadAsync();
        Assert.Equal("dsn-v1", previous!.PostgresDsn);
    }

    [Fact]
    public async Task Stale_Temp_File_Does_Not_Block_Save()
    {
        // Əvvəlki çökmədən qalmış zibil `.tmp` yeni yazını dayandırmamalıdır.
        await File.WriteAllTextAsync(_path + ".tmp", "əvvəlki çökmədən qalan zibil");

        var mgr = new ConfigManager(_path, Password, _keyPath);
        await mgr.SaveAsync(Config("dsn-v1"));

        var loaded = await mgr.LoadAsync();
        Assert.Equal("dsn-v1", loaded!.PostgresDsn);
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public async Task Truncated_File_Is_Detected_Not_Silently_Accepted()
    {
        // Zədələnmiş fayl SÜKUTLA "boş konfiqurasiya" kimi qəbul edilməməlidir —
        // AES-GCM korlanmanı aşkarlayır (atomik yazı isə onu QARŞISINI ALIR).
        var mgr = new ConfigManager(_path, Password, _keyPath);
        await mgr.SaveAsync(Config("dsn-v1"));

        var blob = await File.ReadAllBytesAsync(_path);
        await File.WriteAllBytesAsync(_path, blob[..(blob.Length / 2)]);

        await Assert.ThrowsAnyAsync<Exception>(() => mgr.LoadAsync());
    }

    private static KompasConfig Config(string dsn) => new(
        PostgresDsn: dsn,
        TenantSupabaseUrl: null,
        TenantSupabaseAnonKey: null,
        VendorSupabaseUrl: null,
        VendorSupabaseAnonKey: null,
        DeviceUuid: "test-device");
}
