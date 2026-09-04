using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using KompasOS.Core.Domain.Storage;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>Keş statistikası — diaqnostika ekranı üçün.</summary>
public sealed record ImageCacheStats(int Hits, int Misses, int Files, long TotalBytes);

/// <summary>
/// Python `storage/image_cache.py` portu — sübut şəkilləri üçün lokal LRU fayl-keşi.
///
/// <para>
/// <b>Niyə lazımdır:</b> «Cərimələrim» ekranı 30 sətir göstərirsə və keş olmasaydı, ekran hər
/// açılışda 30 Drive sorğusu edərdi. Drive API istifadəçi başına ~100 sorğu/100 saniyə verir —
/// ekranı üç dəfə açmaq kvotanı tükədərdi.
/// </para>
///
/// <para>
/// <b>İki hədd — yaş və ölçü:</b> sübut şəkli DƏYİŞMƏZDİR (yükləndikdən sonra redaktə olunmur),
/// ona görə TTL uzun ola bilər. Lakin mağaza PC-sinin diski məhduddur — ümumi ölçü aşıldıqda ƏN
/// KÖHNƏ İSTİFADƏ OLUNMUŞ fayllar silinir (LRU). Keş yalnız PERFORMANS üçündür: fayl silinsə
/// sistem sadəcə yenidən çəkir.
/// </para>
/// </summary>
public sealed class ImageFileCache
{
    private readonly string _directory;
    private readonly int _ttlSeconds;
    private readonly long _maxBytes;
    private readonly ILogger _log;
    private readonly object _gate = new();

    private int _hits;
    private int _misses;

    public const int DefaultTtlSeconds = 30 * 24 * 60 * 60;   // 30 gün
    public const long DefaultMaxBytes = 512L * 1024 * 1024;   // 512 MB

    public ImageFileCache(
        ILogger log, string? directory = null, int ttlSeconds = DefaultTtlSeconds, long maxBytes = DefaultMaxBytes)
    {
        _log = log;
        _directory = directory ?? DefaultCacheDirectory();
        _ttlSeconds = ttlSeconds > 0 ? ttlSeconds : DefaultTtlSeconds;
        _maxBytes = maxBytes > 0 ? maxBytes : DefaultMaxBytes;
        Directory.CreateDirectory(_directory);
    }

    /// <summary><c>%LOCALAPPDATA%\KompasOS\image_cache\</c> — keş istifadəçi profilindədir,
    /// çünki o, silinə bilən müvəqqəti məlumatdır və <c>%ProgramData%</c>-dakı davamlı
    /// vəziyyətlə (config, offline bufer, spool) qarışmamalıdır.</summary>
    public static string DefaultCacheDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable("KOMPASOS_IMAGE_CACHE_DIR");
        if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath!;
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(baseDir, "KompasOS", "image_cache");
    }

    /// <summary>
    /// Fayl adı kimi xam <c>file_id</c> istifadə etmək olmaz: Drive ID-si <c>/</c> və <c>-</c>
    /// saxlaya bilər və fayl sistemində qovluq keçidinə çevrilə bilər. Hash həm təhlükəsiz,
    /// həm də sabit uzunluqdadır.
    /// </summary>
    private string PathFor(StorageReference reference, ImageSize size)
    {
        var raw = Encoding.UTF8.GetBytes($"{reference.CacheKey}|{size}");
        var digest = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        return Path.Combine(_directory, digest + ".bin");
    }

    public byte[]? Get(StorageReference reference, ImageSize size)
    {
        var path = PathFor(reference, size);
        lock (_gate)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                _misses++;
                return null;
            }

            var age = DateTime.UtcNow - info.LastWriteTimeUtc;
            if (age.TotalSeconds > _ttlSeconds)
            {
                TryDelete(path);
                _misses++;
                return null;
            }

            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (IOException)
            {
                // Fayl paralel budama ilə silinmiş ola bilər — keş miss-i kimi davranırıq.
                _misses++;
                return null;
            }

            // LRU üçün «son istifadə» anını yenilə.
            try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch (IOException) { }
            _hits++;
            return data;
        }
    }

    public void Put(StorageReference reference, ImageSize size, byte[] data)
    {
        var path = PathFor(reference, size);
        lock (_gate)
        {
            // Atomik yazı: yarımçıq fayl heç vaxt keşdə «hazır» görünməsin.
            var temporary = path + ".part";
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
            EvictIfNeededLocked();
        }
    }

    public void Invalidate(StorageReference reference)
    {
        lock (_gate)
        {
            foreach (ImageSize size in Enum.GetValues<ImageSize>())
                TryDelete(PathFor(reference, size));
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (var path in Directory.EnumerateFiles(_directory, "*.bin"))
                TryDelete(path);
        }
    }

    public ImageCacheStats GetStats()
    {
        lock (_gate)
        {
            var files = Directory.EnumerateFiles(_directory, "*.bin").Select(f => new FileInfo(f)).ToList();
            return new ImageCacheStats(_hits, _misses, files.Count, files.Sum(f => f.Length));
        }
    }

    private void EvictIfNeededLocked()
    {
        var files = Directory.EnumerateFiles(_directory, "*.bin").Select(f => new FileInfo(f)).ToList();
        var total = files.Sum(f => f.Length);
        if (total <= _maxBytes) return;

        // Ən köhnə İSTİFADƏ olunan əvvəl silinir.
        var removed = 0;
        foreach (var file in files.OrderBy(f => f.LastAccessTimeUtc))
        {
            if (total <= _maxBytes) break;
            var size = file.Length;
            if (!TryDelete(file.FullName)) continue;
            total -= size;
            removed++;
        }

        _log.LogInformation("IMAGE_CACHE_EVICTED removed_files={Removed} remaining_bytes={Bytes}", removed, total);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
