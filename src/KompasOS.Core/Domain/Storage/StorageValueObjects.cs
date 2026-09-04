using System;
using System.Globalization;
using System.Linq;

namespace KompasOS.Core.Domain.Storage;

/// <summary>
/// Python `src/domain/value_objects/storage.py` + `infrastructure/storage/connections.py`
/// portu — Google Drive sübut saxlanmasının dəyər obyektləri.
/// <para>
/// <b>ƏHATƏ DAİRƏSİ:</b> cərimə sübut şəkilləri, işçi sənədləri və aylıq cərimə hesabatı.
/// Profil şəkli və tapşırıq sübutu Supabase Storage-da qalır — bu qatdan KEÇMİR.
/// </para>
/// </summary>
public enum StorageProviderKind
{
    GoogleDrive = 1,
    SupabaseStorage = 2,
}

/// <summary>
/// <c>kompasos.drive_connection_status</c> enum-unun birebir qarşılığı
/// (schema-snapshot: ACTIVE / ARCHIVED / QUOTA_EXCEEDED / REVOKED).
/// </summary>
public enum DriveConnectionStatus
{
    /// <summary>Yeni yükləmələr bu hesaba gedir. Tenant başına YALNIZ BİRİ ola bilər
    /// (<c>uq_drive_one_active_per_tenant</c> qismən unikal indeksi).</summary>
    Active = 1,

    /// <summary>Admin yeni hesab qoşdu, köhnəsi arxivləndi. Oradakı şəkillər HƏLƏ DƏ oxunur —
    /// ona görə refresh token SİLİNMİR.</summary>
    Archived = 2,

    /// <summary>Hesabda yer qalmayıb. Yeni şəkillər lokal növbədə gözləyir; cərimə yaradılması
    /// BLOKLANMIR.</summary>
    QuotaExceeded = 3,

    /// <summary>İstifadəçi Google-da razılığı GERİ ALDI — token nə yazır, nə oxuyur.
    /// <para>
    /// <b>Niyə <see cref="Archived"/> kifayət etmirdi:</b> arxivləmə ADMİNİN qərarıdır və
    /// oradakı şəkillər açılmağa davam edir. Razılıq ləğvi XARİCİ hadisədir və nəticəsi
    /// fərqlidir. İkisini birləşdirsək ekran «Arxivlənib» yazar, administrator isə bunu
    /// normal hal sanardı.
    /// </para></summary>
    Revoked = 4,
}

/// <summary>Şəklin hansı ölçüdə istəndiyi — keş açarının bir hissəsi.</summary>
public enum ImageSize
{
    Full = 1,
    Thumbnail = 2,
}

/// <summary>Növbə elementinin vəziyyəti (Python `UploadStatus`).</summary>
public enum UploadStatus
{
    Pending = 1,

    /// <summary>Bir işçi elementi «claim» edib. <see cref="Pending"/> seçimindən ÇIXIR —
    /// ikinci işçi eyni şəkli Drive-a təkrar yükləyə bilmir. Çökmə halında köhnəlmə müddəti
    /// bitəndən sonra element yenidən claim edilə bilir.</summary>
    Processing = 2,

    Uploaded = 3,

    /// <summary>Müvəqqəti nasazlıq — backoff ilə növbəyə qayıdır.</summary>
    Failed = 4,

    /// <summary>Fayl yararsızdır (ölçü/uzantı/imza) — TƏKRAR CƏHD EDİLMİR.
    /// <see cref="Failed"/>-dən fərqi budur: yüz cəhd də eyni cavabı verəcək.</summary>
    Rejected = 5,
}

/// <summary>
/// Növbə elementinin hansı domen sətrinə aid olduğu. İcazəli fayl formatını da MƏHZ bu seçir
/// (SEC-018) — bax <c>EvidencePayloadValidator</c>.
/// </summary>
public enum UploadOwnerType
{
    /// <summary><c>kompasos.fines.id</c> — cərimə sübut şəkli. YALNIZ şəkil.</summary>
    Fine = 1,

    /// <summary><c>kompasos.employee_documents.id</c> — müqavilə/şəxsiyyət skanı. Şəkil + PDF.</summary>
    EmployeeDocument = 2,

    /// <summary><c>kompasos.field_reports.id</c> — mağaza auditi foto-sübutu. YALNIZ şəkil.</summary>
    FieldReport = 3,

    /// <summary><c>kompasos.support_messages.id</c> — dəstək söhbətinə əlavə. YALNIZ şəkil.</summary>
    SupportMessage = 4,

    /// <summary><c>kompasos.fine_appeals.id</c> — etirazın ƏKS DƏLİLİ (arayış, sərəncam).
    /// Şəkil + PDF: bunlar HAZIRLANMIŞ sənədlərdir və işçiyə çox vaxt PDF kimi verilir.</summary>
    FineAppeal = 5,

    /// <summary>Aylıq cərimə hesabatı — Drive-a yerləşdirilib işçilərlə paylaşılır.
    /// XLSX/PDF, sonradan kiçildilmir.</summary>
    MonthlyFineReport = 6,
}

/// <summary>
/// Drive hesabının kvota vəziyyəti. <c>TotalBytes = null</c> — limitsiz plan (Google
/// <c>storageQuota.limit</c> sahəsini ümumiyyətlə göndərmir).
/// </summary>
public readonly record struct QuotaStatus(long UsedBytes, long? TotalBytes)
{
    /// <summary>0.0–1.0 aralığında istifadə nisbəti. Limitsiz planda həmişə 0.</summary>
    public double UsageRatio =>
        TotalBytes is > 0 ? Math.Min(1.0, (double)UsedBytes / TotalBytes.Value) : 0.0;

    /// <summary>UI/bildiriş mətni üçün tam faiz.</summary>
    public int Percent => (int)Math.Round(UsageRatio * 100, MidpointRounding.AwayFromZero);

    /// <summary>Yer qalmayıb — yeni yükləmə mümkün deyil.</summary>
    public bool IsFull => TotalBytes is > 0 && UsedBytes >= TotalBytes.Value;
}

/// <summary>
/// Yüklənmiş faylın ünvanı.
/// <para>
/// <b>Niyə <see cref="ConnectionId"/> də saxlanılır:</b> <see cref="FileId"/> tək başına
/// kifayət etmir. Admin yeni Drive hesabı qoşanda köhnəsi arxivlənir; oxuma HEÇ VAXT «aktiv
/// bağlantı»dan istifadə etmir, HƏMİŞƏ sətirdə yazılmış bağlantıdan — yəni «keçid qırılması»
/// struktur olaraq mümkün deyil.
/// </para>
/// </summary>
public sealed record StorageReference(
    StorageProviderKind Provider,
    string FileId,
    Guid? ConnectionId,
    string? FolderId = null)
{
    public static StorageReference Drive(string fileId, Guid connectionId, string? folderId = null) =>
        new(StorageProviderKind.GoogleDrive, fileId, connectionId, folderId);

    /// <summary>Lokal fayl keşinin açarı — hesab + fayl cütü.</summary>
    public string CacheKey =>
        $"{Provider}|{ConnectionId?.ToString() ?? "-"}|{FileId}";
}

/// <summary>
/// <c>kompasos.drive_connections</c> sətri. <b>Refresh token QƏSDƏN DAXİL DEYİL</b> —
/// o, yalnız <c>IDriveConnectionRepository.GetRefreshTokenAsync</c> ilə, açıq şəkildə
/// istənildikdə deşifrə olunur. Beləliklə siyahı sorğusu təsadüfən sirri yaddaşa gətirmir.
/// </summary>
public sealed record DriveConnection(
    Guid Id,
    Guid TenantId,
    string GoogleAccountEmail,
    DriveConnectionStatus Status,
    string? RootFolderId = null,
    long? QuotaUsedBytes = null,
    long? QuotaTotalBytes = null,
    DateTimeOffset? QuotaCheckedAtUtc = null,
    DateTimeOffset? QuotaWarningSentAtUtc = null,
    DateTimeOffset? ConnectedAtUtc = null,
    DateTimeOffset? ArchivedAtUtc = null,
    string? LastError = null,
    DateTimeOffset? LastErrorAtUtc = null)
{
    public bool AcceptsUploads => Status == DriveConnectionStatus.Active;

    public QuotaStatus? Quota =>
        QuotaUsedBytes is long used ? new QuotaStatus(used, QuotaTotalBytes) : null;

    /// <summary>UI üçün Azərbaycanca etiket (Python `quota_monitor.status_label`).</summary>
    public static string StatusLabel(DriveConnectionStatus status) => status switch
    {
        DriveConnectionStatus.Active => "Aktiv",
        DriveConnectionStatus.Archived => "Arxivlənib",
        DriveConnectionStatus.QuotaExceeded => "Yer qalmayıb",
        DriveConnectionStatus.Revoked => "İcazə ləğv edilib",
        _ => status.ToString(),
    };
}

/// <summary>Yüklənməni gözləyən növbə elementi (Python `PendingUpload`).</summary>
public sealed record PendingUpload(
    string Id,
    Guid TenantId,
    UploadOwnerType OwnerType,
    string OwnerId,
    Guid StoreId,
    string FileName,
    string SpoolPath,
    DateTimeOffset TakenAtUtc,
    int Attempts,
    UploadStatus Status,
    string? LastError = null,
    // Spool faylı AES-256-GCM ilə şifrəlidir. Xam bayt oxuyan kod onu deşifrə ETMİR —
    // `IEvidenceUploadQueue.ReadPlaintextAsync` yeganə düzgün oxu yoludur.
    bool IsEncrypted = false,
    // YALNIZ `UploadStatus.Uploaded` sətirlərdə dolu. Bağlantı yazısının TƏKRARI üçün
    // saxlanılır — istinadı bərpa etmək faylı yenidən yükləməkdən qat-qat ucuzdur və
    // Drive-da ikinci nüsxə yaratmır.
    string? DriveFileId = null,
    string? ConnectionId = null,
    // Fayl Drive-dadır, LAKİN sahib sətrinə istinad hələ YAZILMAYIB.
    bool LinkPending = false);

/// <summary>
/// Bir yükləmə dövrəsinin hesabatı. <see cref="Rejected"/> <see cref="Failed"/>-dan AYRI
/// sayılır: biri gözləməklə keçir, digəri müdaxilə tələb edir — «50 uğursuz» xəbərində bu
/// fərq itməməlidir.
/// </summary>
public sealed class UploadRunReport
{
    public int Attempted { get; set; }
    public int Uploaded { get; set; }
    public int Failed { get; set; }
    public int Rejected { get; set; }

    /// <summary>Bu dövrədə sahib sətrinə YAZILAN istinad sayı. <see cref="Uploaded"/>-dan
    /// AYRIDIR: fayl Drive-a gedə, cərimə sətrinə yazı isə uğursuz ola bilər.</summary>
    public int LinksWritten { get; set; }

    /// <summary>Hələ də yazıla bilməyən istinadlar — növbəti dövrədə TƏKRAR cəhd edilir.</summary>
    public int LinksPending { get; set; }

    public bool SkippedNoConnection { get; set; }

    public System.Collections.Generic.List<string> Errors { get; } = new();
}

/// <summary>
/// Kvota yoxlamasının nəticəsi — planlayıcı və diaqnostika ekranı üçün.
/// <para>
/// <b>Niyə Core-da:</b> nəticəni <c>IDriveScope</c> portu qaytarır; Infrastructure tipi
/// olsaydı, port öz implementasiyasına istinad etməli olardı və qat sırası pozulardı.
/// </para>
/// </summary>
public sealed class QuotaCheckResult
{
    public bool Checked { get; set; }
    public QuotaStatus? Quota { get; set; }
    public bool WarningSent { get; set; }
    public bool MarkedExceeded { get; set; }

    /// <summary>Razılıq geri alındığı üçün bağlantı REVOKED-a keçdi.</summary>
    public bool MarkedRevoked { get; set; }

    /// <summary>Yoxlama aparılmadısa SƏBƏB. <c>null</c> deyilsə, çağıran onu göstərməli/
    /// loglamalıdır — sükutla «yoxlanıldı» sayılmamalıdır.</summary>
    public string? Error { get; set; }
}

/// <summary>
/// Drive qovluq adlandırma qaydaları. Aylıq rotasiya AYRICA ƏMƏLİYYAT DEYİL — ad sxeminin
/// nəticəsidir: yol <c>KompasOS/{Mağaza}/{İl-Ay}/</c> olduğu üçün ay dəyişəndə axtarış açarı
/// da dəyişir və yeni qovluq öz-özünə yaranır. Cron uğursuz olsa belə sistem düzgün davranır.
/// </summary>
public static class DriveFolderNaming
{
    /// <summary>Bütün tenant fayllarının kök qovluğu (Drive-ın «My Drive» səviyyəsində).</summary>
    public const string RootFolderName = "KompasOS";

    /// <summary>Aylıq cərimə hesabatlarının kök altı qovluğu.</summary>
    public const string MonthlyReportFolderName = "Aylıq Cərimə Hesabatları";

    /// <summary><c>YYYY-MM</c> — DB-dəki <c>chk_folder_year_month</c> CHECK-i ilə EYNİ format.</summary>
    public static string YearMonth(DateTimeOffset moment) =>
        moment.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>
    /// Drive qovluq adı üçün təhlükəsiz ad. <b>Azərbaycan hərfləri SAXLANILIR</b> — bu, insanın
    /// Drive-da gördüyü addır və «Yataş Babək» → «Yatas Babek» olmamalıdır. Yalnız Drive axtarış
    /// sorğusunu poza bilən simvollar təmizlənir.
    /// </summary>
    public static string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Adsız Mağaza";
        var cleaned = new string(name.Where(ch => !"\\/'\"\n\r\t".Contains(ch)).ToArray()).Trim();
        if (cleaned.Length == 0) return "Adsız Mağaza";
        return cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }
}
