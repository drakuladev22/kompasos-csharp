using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace KompasOS.Infrastructure.Storage;

/// <summary><c>store_id → mağaza adı</c> — qovluq adı üçün. Ayrıca sinif, çünki provider-in
/// DB-ni tanımasını istəmirik: adları çağıran tərəf (use case) verir.</summary>
public sealed class StoreNameResolver
{
    private readonly Dictionary<Guid, string> _names;

    public StoreNameResolver(IReadOnlyDictionary<Guid, string>? names = null) =>
        _names = names is null ? new Dictionary<Guid, string>() : new Dictionary<Guid, string>(names);

    public void Register(Guid storeId, string name) => _names[storeId] = name;

    public string NameFor(Guid storeId) =>
        _names.TryGetValue(storeId, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : $"Mağaza-{storeId.ToString()[..8]}";
}

/// <summary>Şəkil emalının tənzimlənən dəyərləri — Root <c>system_limits</c> pəncərəsi.</summary>
public sealed record EvidenceImageOptions
{
    /// <summary>85 gözlə seçilməyən itki verir və faylı orijinaldan ~4–6 dəfə kiçildir.
    /// Aşağı hüdud 40-dır — ondan aşağı keyfiyyətdə şəkil sübut kimi yararsız olardı.</summary>
    public int JpegQuality { get; init; } = 85;

    public int FullMaxEdgePx { get; init; } = 1600;

    public int ThumbnailMaxEdgePx { get; init; } = 320;

    /// <summary><c>system_limits.MAX_UPLOAD_SIZE_BYTES</c>. Sıfır/mənfi dəyər həddi SÖNDÜRMÜR,
    /// defolta qaytarır: səhv konfiqurasiya 5 MB-lıq qorumanı sükutla itirməməlidir.</summary>
    public int MaxUploadBytes { get; init; } = EvidencePayloadValidator.DefaultMaxUploadBytes;
}

/// <summary>
/// Python `storage/google_drive.py` portu — üç hissəni birləşdirir:
/// <see cref="IDriveApi"/> (REST), <see cref="DriveFolderResolver"/> (lazy qovluq),
/// <see cref="ImageFileCache"/> (lokal fayl keşi).
///
/// <para>
/// <b>Thumbnail niyə Drive-dan deyil, LOKAL yaradılır:</b> Drive-ın <c>thumbnailLink</c> sahəsi
/// (a) qısa müddətli imzalı URL-dir, (b) onu almaq üçün ayrıca <c>files.get</c> lazımdır,
/// (c) URL-in özünü çəkmək üçüncü sorğudur — yəni siyahıdakı hər sətir üçün 2–3 şəbəkə gedişi.
/// Bunun əvəzinə tam bayt BİR dəfə çəkilib keşlənir, thumbnail isə həmin baytlardan lokal
/// yaradılıb ayrıca keşlənir: ikinci açılışda şəbəkə sorğusu SIFIRDIR.
/// </para>
/// </summary>
public sealed class GoogleDriveStorageProvider : IEvidenceStorageProvider
{
    private readonly IDriveApi _api;
    private readonly IDriveFolderResolver _folders;
    private readonly ImageFileCache _cache;
    private readonly StoreNameResolver _storeNames;
    private readonly EvidenceImageOptions _options;
    private readonly ILogger _log;

    public GoogleDriveStorageProvider(
        IDriveApi api,
        IDriveFolderResolver folders,
        ImageFileCache cache,
        Guid connectionId,
        ILogger log,
        StoreNameResolver? storeNames = null,
        EvidenceImageOptions? options = null)
    {
        _api = api;
        _folders = folders;
        _cache = cache;
        ConnectionId = connectionId;
        _log = log;
        _storeNames = storeNames ?? new StoreNameResolver();
        _options = options ?? new EvidenceImageOptions();
    }

    public Guid ConnectionId { get; }

    // ------------------------------- yükləmə ---------------------------------- //

    public async Task<StorageReference> UploadAsync(
        byte[] fileBytes, string fileName, Guid storeId, DateTimeOffset takenAtUtc,
        UploadOwnerType ownerType, CancellationToken ct = default)
    {
        // İKİNCİ VALIDASİYA QATI: növbə onu artıq `EnqueueAsync`-də yoxlayıb, lakin hədd
        // sonradan aşağı salınmış ola bilər və köhnə növbə sətirləri hələ də gözləyir.
        EvidencePayloadValidator.Validate(fileBytes, fileName, _options.MaxUploadBytes, ownerType);

        byte[] payload;
        string mime;
        if (EvidencePayloadValidator.IsImageUpload(fileName))
        {
            (payload, mime) = Downscale(fileBytes, _options.FullMaxEdgePx, _options.JpegQuality, _log);
        }
        else
        {
            // PDF/XLSX KİÇİLDİLMİR: sənəd MƏTNDİR — «kənar ölçüsü» anlayışı yoxdur və hər hansı
            // çevirmə imzalı müqaviləni DƏYİŞDİRMƏK olardı.
            payload = fileBytes;
            mime = EvidencePayloadValidator.MimeTypeFor(fileName);
        }

        var folderId = await _folders
            .ResolveAsync(storeId, _storeNames.NameFor(storeId), takenAtUtc, ct)
            .ConfigureAwait(false);

        var safeName = UniqueName(fileName, takenAtUtc);
        var fileId = await _api.UploadFileAsync(safeName, payload, folderId, mime, ct).ConfigureAwait(false);

        var reference = StorageReference.Drive(fileId, ConnectionId, folderId);

        if (EvidencePayloadValidator.IsImageUpload(fileName))
        {
            // Yeni yüklənən şəkil dərhal keşə qoyulur: operator cəriməni yaratdıqdan sonra
            // siyahıda onu görmək üçün Drive-a getməsin.
            //
            // SƏNƏD KEŞLƏNMİR: keş ŞƏKİL keşidir və oradan gələn bayt thumbnail yolunda
            // kiçiltməyə verilir — PDF orada uğursuz olardı.
            _cache.Put(reference, ImageSize.Full, payload);
        }

        return reference;
    }

    // -------------------------------- oxuma ----------------------------------- //

    public async Task<byte[]> GetImageBytesAsync(
        StorageReference reference, ImageSize size, CancellationToken ct = default)
    {
        var cached = _cache.Get(reference, size);
        if (cached is not null) return cached;

        if (reference.Provider != StorageProviderKind.GoogleDrive)
            throw new StorageException(
                $"Bu provider yalnız Drive istinadlarını oxuyur: {reference.Provider}",
                context: new Dictionary<string, string> { ["provider"] = reference.Provider.ToString() });

        var full = _cache.Get(reference, ImageSize.Full);
        if (full is null)
        {
            full = await _api.DownloadFileAsync(reference.FileId, ct).ConfigureAwait(false);
            _cache.Put(reference, ImageSize.Full, full);
        }

        if (size == ImageSize.Full) return full;

        var (thumbnail, _) = Downscale(full, _options.ThumbnailMaxEdgePx, _options.JpegQuality, _log);
        _cache.Put(reference, ImageSize.Thumbnail, thumbnail);
        return thumbnail;
    }

    public async Task<bool> DeleteAsync(StorageReference reference, CancellationToken ct = default)
    {
        var removed = await _api.DeleteFileAsync(reference.FileId, ct).ConfigureAwait(false);
        _cache.Invalidate(reference);
        return removed;
    }

    public Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default) => _api.GetQuotaAsync(ct);

    // ------------------------------- daxili ----------------------------------- //

    /// <summary>
    /// Eyni adlı iki fayl bir qovluqda qarışmasın deyə vaxt-möhürü əlavə edir. Drive eyniadlı
    /// fayllara icazə verir (ID-lər fərqlidir), lakin insan qovluğa baxanda «photo.jpg» adlı 40
    /// fayl faydasızdır.
    /// <para>
    /// UZANTI: şəkillər üçün həmişə <c>.jpg</c> (kiçiltmə hər şeyi JPEG-ə çevirir); sənəd
    /// kiçildilmədiyi üçün onun uzantısı SAXLANILIR — <c>.jpg</c> adlı PDF-i nə Drive önizləməsi,
    /// nə də admin aça bilməzdi.
    /// </para>
    /// </summary>
    internal static string UniqueName(string fileName, DateTimeOffset takenAt)
    {
        var stamp = takenAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var dot = fileName.LastIndexOf('.');
        var stem = dot < 0 ? fileName : fileName[..dot];
        if (stem.Length > 60) stem = stem[..60];
        var extension = EvidencePayloadValidator.IsImageUpload(fileName)
            ? ".jpg"
            : EvidencePayloadValidator.SuffixOf(fileName);
        return $"{stamp}_{stem}{extension}";
    }

    /// <summary>
    /// Şəkli maksimum kənara sığdırır və JPEG-ə çevirir (Python `_downscale`, Pillow → OpenCvSharp).
    ///
    /// <para>
    /// <b>Uğursuzluqda orijinal baytlar qaytarılır</b> — bu, fail-silent DEYİL: kiçiltmə
    /// OPTİMALLAŞDIRMADIR (kanal yükünü azaldır), yükləmənin DÜZGÜNLÜYÜ ondan asılı deyil.
    /// Fayl hər halda Drive-a gedir, hadisə isə WARNING kimi jurnala düşür. Alternativ — bütün
    /// yükləməni dayandırmaq — kodek problemi ucbatından sübutu itirmək olardı.
    /// </para>
    /// <para>
    /// <c>ImreadModes.Color</c> alfa kanalını atır: JPEG alfa dəstəkləmir və çevirmə olmasa
    /// PNG/WebP mənbəli şəkillərin kodlanması uğursuz olardı (Python-dakı <c>convert("RGB")</c>).
    /// </para>
    /// </summary>
    internal static (byte[] Bytes, string Mime) Downscale(byte[] data, int maxEdge, int quality, ILogger log)
    {
        if (maxEdge <= 0) maxEdge = 1600;
        quality = Math.Clamp(quality, 40, 100);

        try
        {
            using var source = Cv2.ImDecode(data, ImreadModes.Color);
            if (source.Empty())
            {
                log.LogWarning("EVIDENCE_DECODE_FAILED impact=şəkil-kiçildilmədi bytes={Bytes}", data.Length);
                return (data, EvidencePayloadValidator.JpegMimeType);
            }

            var longestEdge = Math.Max(source.Width, source.Height);
            using var scaled = longestEdge > maxEdge
                ? source.Resize(
                    new Size(
                        Math.Max(1, (int)Math.Round(source.Width * (double)maxEdge / longestEdge)),
                        Math.Max(1, (int)Math.Round(source.Height * (double)maxEdge / longestEdge))),
                    interpolation: InterpolationFlags.Area)
                : source.Clone();

            Cv2.ImEncode(".jpg", scaled, out var encoded, new ImageEncodingParam(ImwriteFlags.JpegQuality, quality));
            return (encoded, EvidencePayloadValidator.JpegMimeType);
        }
        catch (OpenCVException ex)
        {
            log.LogWarning(ex, "EVIDENCE_DOWNSCALE_FAILED impact=şəkil-orijinal-ölçüdə-yüklənir");
            return (data, EvidencePayloadValidator.JpegMimeType);
        }
    }
}
