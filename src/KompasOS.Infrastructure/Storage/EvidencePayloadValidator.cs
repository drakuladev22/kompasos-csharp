using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using KompasOS.Core.Domain.Storage;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Python `storage/google_drive.validate_evidence_payload` portu — yükün ölçü/uzantı/imza
/// yoxlaması. <b>Qayda BİR yerdədir:</b> həm növbə (<see cref="SqliteEvidenceUploadQueue"/>),
/// həm də provider (<see cref="GoogleDriveStorageProvider"/>) məhz bunu çağırır. İki yerdə
/// təkrar yazılsaydı, biri dəyişəndə digəri sükutla köhnə qalardı — halbuki növbə yararsız
/// faylı diskə yazır və provider onu sonradan rədd edir, yəni iki tərəf EYNİ cavabı verməlidir.
///
/// <para>
/// <b>İCAZƏLİ FORMAT SAHİB TİPİNƏ GÖRƏ AYRILIR (SEC-018).</b> Vahid siyahı GENİŞLƏNDİRİLMİR,
/// çünki bu, cərimə tərəfini də açardı:
/// <list type="bullet">
/// <item>Cərimə sübutu kameradan gələn FOTO-dur. Ora PDF qəbul etməyin əməliyyat səbəbi yoxdur,
/// hücum səthini isə genişləndirər — PDF konteyner formatıdır (JavaScript, qoşma fayl, xarici
/// istinad daşıya bilər).</item>
/// <item>İşçi sənədi (müqavilə, şəxsiyyət vəsiqəsi) və etiraz sübutu (həkim arayışı, sərəncam)
/// PRAKTİKADA PDF olur — yalnız şəkil qəbul etsək əsas istifadə halı işləməzdi.</item>
/// </list>
/// Naməlum sahib tipi ƏN DAR siyahıya (yalnız şəkil) düşür — fail-closed.
/// </para>
///
/// <para>
/// <b>Niyə siyahı konfiqurasiyada deyil (kodda):</b> <c>MAX_UPLOAD_SIZE_BYTES</c> MİQDARDIR —
/// Root onu dəyişəndə qorumanın NÖVÜ dəyişmir, yalnız hədd sürüşür. Uzantı siyahısı isə hücum
/// SƏTHİNİN ÖZÜDÜR: cədvələ bir sətir (<c>.svg</c>, <c>.html</c>, <c>.exe</c>) əlavə etmək icra
/// oluna bilən məzmuna yol açardı və — daha pisi — həmin format üçün imza yoxlaması
/// OLMADIĞINDAN aşağıdakı məzmun qatı sükutla keçilərdi.
/// </para>
/// </summary>
public static class EvidencePayloadValidator
{
    /// <summary>Bölmə 6: maksimum 5 MB — DEFOLT dəyər (Root <c>MAX_UPLOAD_SIZE_BYTES</c>-in
    /// fallback-ı). Sıfır/mənfi konfiqurasiya həddi SÖNDÜRMÜR, defolta qaytarır.</summary>
    public const int DefaultMaxUploadBytes = 5 * 1024 * 1024;

    public const string PdfExtension = ".pdf";
    public const string PdfMimeType = "application/pdf";
    public const string JpegMimeType = "image/jpeg";

    /// <summary>Hesabat faylları — XLSX/PDF (aylıq cərimə hesabatı).</summary>
    public const string XlsxExtension = ".xlsx";
    public const string XlsxMimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly ImmutableHashSet<string> ImageExtensions =
        ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, ".jpg", ".jpeg", ".png", ".webp");

    private static readonly ImmutableHashSet<string> DocumentExtensions =
        ImageExtensions.Add(PdfExtension);

    private static readonly ImmutableHashSet<string> ReportExtensions =
        ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, XlsxExtension, PdfExtension);

    private static readonly IReadOnlyDictionary<UploadOwnerType, ImmutableHashSet<string>> AllowedByOwner =
        new Dictionary<UploadOwnerType, ImmutableHashSet<string>>
        {
            [UploadOwnerType.Fine] = ImageExtensions,
            // Dəstək əlavəsi YALNIZ ŞƏKİL: PDF-i açsaydıq, işçi «logu göndər» tapşırığını
            // ixtiyari sənədlə əvəz edə bilərdi və imza yoxlaması yan keçilərdi.
            [UploadOwnerType.SupportMessage] = ImageExtensions,
            [UploadOwnerType.EmployeeDocument] = DocumentExtensions,
            // Sahə hesabatının sübutu MÜŞAHİDƏDİR — vitrinin, kassanın həmin andakı vəziyyəti.
            // Onu təsdiqləyən şey kameranın kadrıdır; PDF isə HAZIRLANMIŞ sənəddir.
            [UploadOwnerType.FieldReport] = ImageExtensions,
            [UploadOwnerType.FineAppeal] = DocumentExtensions,
            [UploadOwnerType.MonthlyFineReport] = ReportExtensions,
        };

    /// <summary>Rədd mətnləri sahib tipinə görə seçilir və HƏRFİ SABİTDİR (dəstdən qurulan
    /// sətir təsadüfi sıralanardı).</summary>
    private static readonly IReadOnlyDictionary<UploadOwnerType, string> FormatMessages =
        new Dictionary<UploadOwnerType, string>
        {
            [UploadOwnerType.Fine] = "Yalnız .jpg, .png və .webp formatları qəbul olunur.",
            [UploadOwnerType.EmployeeDocument] = "Yalnız .jpg, .png, .webp və .pdf formatları qəbul olunur.",
            [UploadOwnerType.FieldReport] = "Yalnız .jpg, .png və .webp formatları qəbul olunur.",
            [UploadOwnerType.SupportMessage] = "Yalnız .jpg, .png və .webp formatları qəbul olunur.",
            [UploadOwnerType.FineAppeal] = "Yalnız .jpg, .png, .webp və .pdf formatları qəbul olunur.",
            [UploadOwnerType.MonthlyFineReport] = "Hesabat yalnız .xlsx və ya .pdf ola bilər.",
        };

    // İmza baytları. NİYƏ UZANTI KİFAYƏT ETMİR: uzantı fayl adının bir hissəsidir, yəni onu
    // yazan tərəf seçir — `zererli.exe` faylı `sekil.jpg` adı ilə növbəyə düşə bilər.
    private static readonly byte[] JpegMagic = { 0xFF, 0xD8, 0xFF };
    private static readonly byte[] PngMagic = { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] RiffMagic = { (byte)'R', (byte)'I', (byte)'F', (byte)'F' };
    private static readonly byte[] WebpTag = { (byte)'W', (byte)'E', (byte)'B', (byte)'P' };

    // ISO 32000-1: sənəd `%PDF-` ilə BAŞLAMALIDIR. Bəzi oxucular ilk 1 KB-da axtarır —
    // biz axtarmırıq: «başlanğıcda olsun» qaydası daha dardır və qanuni sənədlər ona uyğundur.
    private static readonly byte[] PdfMagic = { (byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-' };

    // XLSX = ZIP konteyneri (`PK\x03\x04`).
    private static readonly byte[] ZipMagic = { (byte)'P', (byte)'K', 0x03, 0x04 };

    /// <summary>Sahib tipinin icazəli uzantıları — naməlum tip üçün ƏN DAR dəst (fail-closed).</summary>
    public static IReadOnlySet<string> AllowedExtensionsFor(UploadOwnerType ownerType) =>
        AllowedByOwner.TryGetValue(ownerType, out var set) ? set : ImageExtensions;

    /// <summary>Kiçik hərfli uzantı (<c>.png</c>) — uzantı yoxdursa boş sətir.</summary>
    public static string SuffixOf(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return string.Empty;
        var dot = fileName.LastIndexOf('.');
        return dot < 0 ? string.Empty : fileName[dot..].ToLowerInvariant();
    }

    /// <summary>Fayl PDF kimi yüklənirmi — kiçiltmə/MIME qərarı buna baxır. Yalnız UZANTIYA
    /// baxır və bu kifayətdir: məzmun uyğunluğu <see cref="Validate"/>-də MƏCBURİ yoxlanılır.</summary>
    public static bool IsPdfUpload(string fileName) => SuffixOf(fileName) == PdfExtension;

    /// <summary>Şəkil kimi emal olunmalıdırmı (kiçiltmə + JPEG-ə çevirmə).</summary>
    public static bool IsImageUpload(string fileName) => ImageExtensions.Contains(SuffixOf(fileName));

    /// <summary>Uzantıya uyğun MIME tipi — Drive metadata-sı üçün.</summary>
    public static string MimeTypeFor(string fileName) => SuffixOf(fileName) switch
    {
        PdfExtension => PdfMimeType,
        XlsxExtension => XlsxMimeType,
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => JpegMimeType,
    };

    /// <summary>
    /// Yükü yoxlayır. Uğursuzluqda <see cref="EvidenceValidationException"/> atır — bu, DAİMİ
    /// qərardır və çağıran onu <c>REJECTED</c>-ə yönləndirməlidir, <c>FAILED</c>+backoff-a yox.
    /// </summary>
    /// <param name="ownerType">İcazəli uzantı dəstini MƏHZ bu seçir. Defolt <see cref="UploadOwnerType.Fine"/>
    /// — ən dar dəst, yəni parametri ötürməyi unudan çağırış yeri qorumanı zəiflətmir, sərtləşdirir.</param>
    public static void Validate(
        byte[] fileBytes,
        string fileName,
        int maxBytes = DefaultMaxUploadBytes,
        UploadOwnerType ownerType = UploadOwnerType.Fine)
    {
        if (maxBytes <= 0) maxBytes = DefaultMaxUploadBytes;

        var allowed = AllowedExtensionsFor(ownerType);
        // Cərimə tərəfindəki mətnlər hərfi-hərfinə saxlanılır; sənəd tərəfində «Şəkil» sözü
        // yanlış olardı — orada PDF də qanunidir.
        var noun = allowed.Contains(PdfExtension) ? "Fayl" : "Şəkil";

        if (fileBytes is null || fileBytes.Length == 0)
            throw new EvidenceValidationException("Boş fayl yüklənə bilməz", "Boş fayl yüklənə bilməz.");

        if (fileBytes.Length > maxBytes)
        {
            var megabytes = maxBytes / (1024 * 1024);
            throw new EvidenceValidationException(
                $"{noun} {megabytes} MB-dan böyükdür",
                $"{noun} çox böyükdür (maksimum {megabytes} MB).",
                new Dictionary<string, string>
                {
                    ["bytes"] = fileBytes.Length.ToString(CultureInfo.InvariantCulture),
                    ["limit"] = maxBytes.ToString(CultureInfo.InvariantCulture),
                });
        }

        var suffix = SuffixOf(fileName);
        if (!allowed.Contains(suffix))
        {
            throw new EvidenceValidationException(
                $"Dəstəklənməyən format: {(suffix.Length == 0 ? "(uzantı yoxdur)" : suffix)}",
                FormatMessages.TryGetValue(ownerType, out var msg) ? msg : FormatMessages[UploadOwnerType.Fine],
                new Dictionary<string, string> { ["owner_type"] = ownerType.ToString() });
        }

        // PDF-də UZANTI–MƏZMUN UYĞUNLUĞU MƏCBURİDİR, şəkillərdən fərqli olaraq. Səbəb: şəkil
        // yolunda baytlar kiçildilib YENİDƏN JPEG kimi yazılır — yəni Drive-a gedən fayl həmişə
        // şəkildir. PDF yolunda isə kiçiltmə YOXDUR, bayt olduğu kimi saxlanır; uyğunluğu
        // yoxlamasaq `.pdf` adı ilə İSTƏNİLƏN məzmun Drive-a düşərdi.
        if (suffix == PdfExtension)
        {
            if (!StartsWith(fileBytes, PdfMagic))
                throw new EvidenceValidationException(
                    "Fayl məzmunu PDF deyil",
                    "Seçilmiş fayl düzgün PDF deyil (məzmun PDF imzası ilə başlamır).",
                    new Dictionary<string, string> { ["head"] = Head(fileBytes, 5) });
            return;
        }

        if (suffix == XlsxExtension)
        {
            // XLSX = ZIP. Eyni əsaslandırma: hesabat da kiçildilmir, bayt olduğu kimi gedir.
            if (!StartsWith(fileBytes, ZipMagic))
                throw new EvidenceValidationException(
                    "Fayl məzmunu XLSX deyil",
                    "Seçilmiş fayl düzgün Excel faylı deyil.",
                    new Dictionary<string, string> { ["head"] = Head(fileBytes, 4) });
            return;
        }

        if (!LooksLikeImage(fileBytes))
            throw new EvidenceValidationException(
                "Fayl məzmunu şəkil deyil",
                "Seçilmiş fayl şəkil deyil (JPEG, PNG və ya WEBP olmalıdır).",
                new Dictionary<string, string> { ["head"] = Head(fileBytes, 4) });
    }

    /// <summary>
    /// İlk baytlar tanınan şəkil imzasına uyğundurmu. İmza UZANTI ilə tutuşdurulmur (məs. `.jpg`
    /// adlı PNG rədd edilmir): belə uyğunsuzluq zərərsizdir və kiçiltmə onsuz da hər şeyi JPEG-ə
    /// çevirir. Burada cavablandırılan sual dardır — bu, ümumiyyətlə şəkildirmi?
    /// </summary>
    public static bool LooksLikeImage(byte[] data)
    {
        if (data is null) return false;
        if (StartsWith(data, JpegMagic) || StartsWith(data, PngMagic)) return true;
        if (!StartsWith(data, RiffMagic) || data.Length < 12) return false;
        for (var i = 0; i < WebpTag.Length; i++)
            if (data[8 + i] != WebpTag[i]) return false;
        return true;
    }

    private static bool StartsWith(byte[] data, byte[] magic)
    {
        if (data is null || data.Length < magic.Length) return false;
        for (var i = 0; i < magic.Length; i++)
            if (data[i] != magic[i]) return false;
        return true;
    }

    private static string Head(byte[] data, int count) =>
        Convert.ToHexString(data, 0, Math.Min(count, data.Length)).ToLowerInvariant();
}
