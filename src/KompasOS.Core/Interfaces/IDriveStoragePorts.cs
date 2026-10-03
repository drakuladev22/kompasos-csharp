using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Bir Drive hesabı üçün nazik API örtüyü (Python `storage/drive_api.py` portu).
/// <para>
/// <b>Niyə port:</b> testlərin real Drive olmadan işləməsi üçün. Bütün növbə/qovluq/kvota
/// məntiqi bu interfeys üzərində qurulub — fake implementasiya bütün axını yoxlaya bilir.
/// </para>
/// </summary>
public interface IDriveApi
{
    /// <summary>Ada görə qovluq axtarır. Tapılmazsa <c>null</c>.</summary>
    Task<string?> FindFolderAsync(string name, string? parentId, CancellationToken ct = default);

    Task<string> CreateFolderAsync(string name, string? parentId, CancellationToken ct = default);

    /// <summary>Varsa tapır, yoxdursa yaradır.</summary>
    Task<string> EnsureFolderAsync(string name, string? parentId, CancellationToken ct = default);

    /// <summary>Multipart yükləmə. Fayl PRIVATE qalır — heç bir paylaşım verilmir
    /// (paylaşım YALNIZ <see cref="ShareWithReaderAsync"/> ilə, açıq şəkildə).</summary>
    Task<string> UploadFileAsync(
        string fileName, byte[] content, string parentId, string mimeType, CancellationToken ct = default);

    /// <summary>
    /// Böyük fayl üçün hissə-hissə (resumable) yükləmə — axın yaddaşa bütöv oxunmur, qırılan
    /// kanalda serverin saxladığı yerdən davam edilir. Fayl PRIVATE qalır.
    /// <para>
    /// <b>Niyə multipart yetmir:</b> ehtiyat nüsxə zamanla onlarla MB olur; multipart bütün faylı
    /// bir sorğuda göndərir və yavaş mağaza kanalında sorğu taymautuna düşər, hər cəhd isə
    /// SIFIRDAN başlayardı.
    /// </para>
    /// </summary>
    /// <param name="content">Geri sarıla bilən axın (davam üçün <c>Seek</c> lazımdır).</param>
    /// <returns>Drive fayl ID-si və Drive-ın hesabladığı MD5 (yoxlama üçün).</returns>
    Task<DriveUploadResult> UploadFileResumableAsync(
        string fileName, Stream content, long length, string parentId, string mimeType, CancellationToken ct = default);

    Task<byte[]> DownloadFileAsync(string fileId, CancellationToken ct = default);

    /// <summary><c>false</c> — fayl artıq yox idi (404). Bu XƏTA sayılmır: məqsədə çatılıb.</summary>
    Task<bool> DeleteFileAsync(string fileId, CancellationToken ct = default);

    Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default);

    Task<string> GetAccountEmailAsync(CancellationToken ct = default);

    /// <summary>
    /// Faylı KONKRET e-poçt ünvanına oxu icazəsi ilə paylaşır (aylıq hesabat üçün).
    /// <para>
    /// <b>«Linki olan hər kəs» QƏSDƏN YOXDUR:</b> aylıq cərimə hesabatı işçilərin adları, məbləğ
    /// və səbəbləri ilə şəxsi məlumatdır. Açıq link Google indeksinə düşə və şirkətdən kənara
    /// çıxa bilər — geri qaytarmaq isə mümkün deyil. Ünvana bağlı icazə hər alıcını audit izində
    /// görünən edir.
    /// </para>
    /// </summary>
    Task GrantReaderAsync(string fileId, string email, CancellationToken ct = default);

    /// <summary>Faylın brauzerdə açıla bilən ünvanı (<c>webViewLink</c>) — bildirişə qoymaq üçün.</summary>
    Task<string> GetWebViewLinkAsync(string fileId, CancellationToken ct = default);
}

/// <summary>
/// Google Cloud layihəsinin OAuth klient məlumatları.
/// <para>
/// <b>Bunlar TENANT-a deyil, TƏTBİQƏ aiddir</b> (bir Google Cloud layihəsi, hər tenant öz hesabı
/// ilə razılıq verir) — ona görə tenant DB-sində DEYİL, mühit dəyişənində və ya DPAPI ilə
/// qorunmuş lokal faylda saxlanılır. Mənbə faylında, XAML-də və ya commit olunmuş config-də
/// HEÇ VAXT olmur (CLAUDE.md qaydası).
/// </para>
/// </summary>
public sealed record DriveOAuthClient(string ClientId, string ClientSecret);

/// <summary>OAuth klient məlumatlarını təhlükəsiz mənbədən oxuyan port.</summary>
public interface IDriveOAuthClientProvider
{
    /// <summary>Konfiqurasiya olunmayıbsa <c>null</c> — çağıran tərəf ekranda «Google Cloud
    /// tərəfi qurulmayıb» mesajı göstərir, sükutla uğursuz olmur.</summary>
    Task<DriveOAuthClient?> GetAsync(CancellationToken ct = default);
}

/// <summary>Razılıq axınının nəticəsi — bağlantı sətrini yaratmaq üçün lazım olan hər şey.</summary>
public sealed record DriveCredentials(string RefreshToken, string AccountEmail);

/// <summary>
/// <c>kompasos.drive_connections</c> reyestri.
/// <para>
/// <b>Hesab dəyişikliyinin məntiqi:</b> yeni hesab qoşulanda köhnəsi ARCHIVED, yenisi ACTIVE olur
/// — BİR tranzaksiyada, çünki <c>uq_drive_one_active_per_tenant</c> iki aktiv sətrin bir an belə
/// mövcud olmasına imkan vermir. Arxivlənmiş bağlantının refresh token-i SAXLANILIR: silinsəydi
/// oradakı şəkillər əbədi əlçatmaz olardı.
/// </para>
/// </summary>
public interface IDriveConnectionRepository
{
    Task<IReadOnlyList<DriveConnection>> ListAllAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default);

    Task<DriveConnection?> GetAsync(TenantScope scope, Guid tenantId, Guid connectionId, CancellationToken ct = default);

    Task<DriveConnection?> GetActiveAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default);

    /// <summary>Aktiv bağlantı yoxdursa <see cref="NoActiveDriveConnectionException"/> atır —
    /// <c>null</c> qaytarmır, çünki sükutlu «heç nə etmə» yolu sübutun itməsi deməkdir.</summary>
    Task<DriveConnection> RequireActiveAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default);

    /// <summary>Yeni hesabı qoşur və AKTİV edir; köhnəsi arxivlənir. Token AES-256-GCM ilə
    /// şifrələnib yazılır — plain-text DB-yə düşmür.</summary>
    Task<DriveConnection> ConnectAsync(
        TenantScope scope, Guid tenantId, string googleAccountEmail, string refreshToken,
        Guid? connectedBy, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Şifrəli token-i deşifrə edir. Çağırış təhlükəsizlik jurnalına düşür.</summary>
    Task<string> GetRefreshTokenAsync(TenantScope scope, Guid tenantId, Guid connectionId, CancellationToken ct = default);

    Task UpdateQuotaAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, QuotaStatus quota,
        DateTimeOffset nowUtc, bool markExceeded, CancellationToken ct = default);

    /// <summary>Razılıq geri alınıb — bağlantını REVOKED edir. Qaytarır: vəziyyət FAKTİKİ
    /// dəyişdimi. İDEMPOTENTDİR: ikinci çağırış <c>false</c> qaytarır, yəni gündəlik iş eyni
    /// bildirişi hər gecə təkrarlamır (alarm yorğunluğu).</summary>
    Task<bool> MarkRevokedAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task MarkQuotaWarningSentAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task SetRootFolderAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, string folderId, CancellationToken ct = default);

    Task RecordErrorAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, string message, CancellationToken ct = default);
}

/// <summary>
/// <c>kompasos.drive_folder_cache</c> portu.
/// <para>
/// <b>Niyə keş DB-dədir, yaddaşda deyil:</b> eyni tenant-ın bir neçə mağaza PC-si var. Yaddaş
/// keşi hər PC-də ayrıca olardı və hər biri Drive-da eyni qovluğu axtarardı. DB keşi bütün
/// PC-lər üçün ortaqdır — Drive API-yə sorğu mağaza/ay başına BİR dəfə gedir.
/// </para>
/// </summary>
public interface IDriveFolderCache
{
    Task<string?> GetAsync(Guid connectionId, Guid storeId, string yearMonth, CancellationToken ct = default);

    Task PutAsync(Guid connectionId, Guid storeId, string yearMonth, string folderId, CancellationToken ct = default);
}

/// <summary><c>KompasOS/{Mağaza}/{İl-Ay}/</c> qovluğunu tapan və ya yaradan port.</summary>
public interface IDriveFolderResolver
{
    Task<string> ResolveAsync(Guid storeId, string storeName, DateTimeOffset moment, CancellationToken ct = default);

    /// <summary>Kök qovluğun ID-si — <c>drive_connections.root_folder_id</c>-yə geri yazmaq üçün.</summary>
    string? RootFolderId { get; }
}

/// <summary>Cərimə sübutu/sənəd üçün Drive saxlanması (Python `GoogleDriveStorageProvider`).</summary>
public interface IEvidenceStorageProvider
{
    Task<StorageReference> UploadAsync(
        byte[] fileBytes, string fileName, Guid storeId, DateTimeOffset takenAtUtc,
        UploadOwnerType ownerType, CancellationToken ct = default);

    Task<byte[]> GetImageBytesAsync(StorageReference reference, ImageSize size, CancellationToken ct = default);

    Task<bool> DeleteAsync(StorageReference reference, CancellationToken ct = default);

    Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default);

    /// <summary>Hansı Drive hesabına bağlıdır — istinad yazarkən lazımdır.</summary>
    Guid ConnectionId { get; }
}

/// <summary>
/// Bağlantı → hazır provider fabriki.
/// <para>
/// OXUMA üçün ARXİVLƏNMİŞ bağlantının provider-i də yaradıla bilir — köhnə şəkillər açılmalıdır.
/// YAZMA isə yalnız <see cref="GetActiveAsync"/> üzərindən gedir.
/// </para>
/// </summary>
public interface IDriveProviderFactory
{
    Task<IEvidenceStorageProvider> ForConnectionAsync(Guid connectionId, CancellationToken ct = default);

    /// <summary>Aktiv bağlantı yoxdursa <see cref="NoActiveDriveConnectionException"/> atır.</summary>
    Task<IEvidenceStorageProvider> GetActiveAsync(CancellationToken ct = default);

    /// <summary>Bağlantı dəyişəndə (yeni hesab, ləğv edilmiş razılıq) keşi atır.</summary>
    void Invalidate(Guid connectionId);
}

/// <summary>
/// Yüklənməni gözləyən faylların lokal SQLite indeksi + disk spool-u.
/// <para>
/// <b>Niyə <see cref="IOfflineBuffer"/> DEYİL:</b> offline bufer DB SƏTİRLƏRİNİN outbox-udur —
/// payload JSON-dur. Şəkil isə megabaytlarla ikili məlumatdır; onu Base64 ilə JSON sütununa
/// yazmaq faylı ~33% şişirdər və hər oxunuşda bütün sətri yaddaşa gətirərdi. Ona görə EYNİ
/// NAXIŞ (SQLite indeks + eksponensial backoff + status), lakin baytlar diskdə ayrıca spool
/// faylındadır. Backoff cədvəli də EYNİDİR (30s → 2dq → 10dq) — iki fərqli gözləmə davranışı
/// nasazlıq zamanı sistemin nə vaxt təkrar cəhd edəcəyini proqnozlaşdırılmaz edərdi.
/// </para>
/// </summary>
public interface IEvidenceUploadQueue
{
    /// <summary>
    /// Faylı növbəyə salır. <b>Yararsız fayl növbəyə ÜMUMİYYƏTLƏ DÜŞMÜR</b> — validasiya diskə
    /// yazmazdan ƏVVƏL işləyir və <see cref="EvidenceValidationException"/> YUXARI ötürülür ki,
    /// operator səbəbi dərhal ekranda görsün.
    /// </summary>
    Task<string> EnqueueAsync(
        Guid tenantId, UploadOwnerType ownerType, string ownerId, Guid storeId,
        string fileName, byte[] content, DateTimeOffset takenAtUtc, DateTimeOffset nowUtc,
        CancellationToken ct = default);

    /// <summary>Oxu-yalnız görünüş (ekran, diaqnostika). Yan təsiri YOXDUR — bir dəfə açılan
    /// diaqnostika ekranı bütün növbəni bloklamamalıdır.</summary>
    Task<IReadOnlyList<PendingUpload>> ListPendingAsync(DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default);

    /// <summary>
    /// <see cref="ListPendingAsync"/>-in ATOMİK variantı — seçilən element <c>PROCESSING</c> olur
    /// və ikinci işçi onu GÖRMÜR. Çökmə halında köhnəlmə müddəti bitəndən sonra element yenidən
    /// claim edilə bilir; sonsuz ilişmə yoxdur.
    /// </summary>
    Task<IReadOnlyList<PendingUpload>> ClaimPendingAsync(DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default);

    /// <summary>Claim-i geri qaytarır (yükləmə HEÇ CƏHD EDİLMƏDİYİ hallar üçün — məs. aktiv
    /// bağlantı yoxdur). Köhnəlmə müddətini gözləmək burada mənasız gecikmə olardı.</summary>
    Task ReleaseAsync(IReadOnlyList<string> entryIds, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task<PendingUpload?> GetAsync(string entryId, CancellationToken ct = default);

    /// <summary>Spool faylının AÇIQ baytı. Şifrəli sətir üçün yeganə düzgün oxu yolu budur.</summary>
    Task<byte[]> ReadPlaintextAsync(PendingUpload item, CancellationToken ct = default);

    Task MarkUploadedAsync(string entryId, StorageReference reference, DateTimeOffset nowUtc, bool deleteSpool = true, CancellationToken ct = default);

    /// <summary>Müvəqqəti nasazlıq — backoff təyin edilir, element <c>PENDING</c>-ə qayıdır.</summary>
    Task<DateTimeOffset> MarkFailedAsync(string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>DAİMİ rədd — təkrar cəhd edilmir. Spool faylı SİLİNMİR: hədd geri qaldırılsa
    /// admin <see cref="RequeueRejectedAsync"/> ilə yenidən cəhd edə bilər.</summary>
    Task MarkRejectedAsync(string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>
    /// Fayl Drive-dadır, LAKİN sahib sətrinə istinad YAZILA BİLMƏDİ.
    /// <para>
    /// <b>Niyə ayrıca vəziyyət:</b> əvvəl bu xəta yalnız loglanırdı və element artıq
    /// <c>UPLOADED</c> olduğu üçün BİR DAHA heç bir dövrəyə düşmürdü — cərimə sətri sübutsuz,
    /// şəkil isə Drive-da sahibsiz qalırdı. 72 saatlıq etiraz pəncərəsində cərimənin YEGANƏ
    /// əsaslandırması məhz odur. İndi status <c>UPLOADED</c> QALIR (fakt dəyişmir: fayl
    /// Drive-dadır) və yalnız YAZI təkrarlanır — Drive-da ikinci nüsxə yaranmır.
    /// </para>
    /// </summary>
    Task<DateTimeOffset> MarkLinkPendingAsync(string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task MarkLinkWrittenAsync(string entryId, CancellationToken ct = default);

    /// <summary>Bağlantı yazısı gözləyən elementlər. Status DƏYİŞMİR — <c>PROCESSING</c>-ə
    /// keçirsək, yazının ortasında çökmüş proses faylı Drive-a İKİNCİ dəfə yükləyərdi.</summary>
    Task<IReadOnlyList<PendingUpload>> ClaimPendingLinksAsync(DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default);

    /// <summary>Rədd edilmiş elementi yenidən növbəyə salır. Qaytarır: alındımı. Spool faylı
    /// yoxdursa <c>false</c> — <c>PENDING</c> etmək daha pis vəziyyət yaradardı.</summary>
    Task<bool> RequeueRejectedAsync(string entryId, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Tam bitmiş işin qeydini silir. <c>REJECTED</c>, <c>link_pending</c> və
    /// <c>PENDING</c>/<c>PROCESSING</c> sətirlərə TOXUNMUR.</summary>
    Task<int> PurgeUploadedAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default);

    Task<IReadOnlyDictionary<UploadStatus, int>> GetCountsAsync(CancellationToken ct = default);
}

/// <summary>
/// Yüklənmiş faylın istinadını SAHİB sətrinə yazan port (<c>fines.evidence_drive_file_id</c>,
/// <c>employee_documents.file_ref</c> və s.).
/// <para>
/// <b>Bu addımın uğursuzluğu UDULMUR</b> — çağıran <see cref="IEvidenceUploadQueue.MarkLinkPendingAsync"/>
/// ilə borcu qeyd edir və növbəti dövrədə təkrarlayır.
/// </para>
/// </summary>
public interface IUploadOwnerLinkWriter
{
    Task WriteAsync(
        TenantScope scope, Guid tenantId, UploadOwnerType ownerType, string ownerId,
        StorageReference reference, CancellationToken ct = default);
}

/// <summary>
/// Kvota xəbərdarlıqlarının çıxış kanalı. Ayrıca Drive kanalı QURULMUR — mövcud bildiriş
/// sistemi istifadə olunur, əks halda admin bildirişləri iki fərqli yerdə axtarardı.
/// Marşrutlaşdırma <c>Permission.CanManageDriveConnection</c> flag-inə görə Root/CEO-yadır.
/// </summary>
public interface IDriveQuotaNotifier
{
    Task NotifyAsync(Guid tenantId, string category, string titleAz, string bodyAz, bool isCritical, CancellationToken ct = default);
}

/// <summary>Aylıq cərimə hesabatının Drive-a yerləşdirilməsi və işçilərlə paylaşılması.</summary>
public interface IMonthlyFineReportPublisher
{
    Task<MonthlyFineReportPublication> PublishAsync(
        TenantScope scope, Guid tenantId, DateTimeOffset period, string fileName,
        byte[] content, IReadOnlyList<string> recipientEmails, CancellationToken ct = default);
}

/// <summary>
/// Aylıq hesabatın nəticəsi. <see cref="FailedRecipients"/> BOŞ OLMAYA BİLƏR və çağıran onu
/// GÖRMƏLİDİR — «hesabat göndərildi» mesajı bir neçə işçinin onu heç vaxt almadığını
/// gizlətməməlidir (fail-silent qadağası).
/// </summary>
public sealed record MonthlyFineReportPublication(
    string FileId,
    string FolderId,
    string WebViewLink,
    int SharedCount,
    IReadOnlyDictionary<string, string> FailedRecipients);

/// <summary>Resumable yükləmənin nəticəsi; <paramref name="Md5Checksum"/> Drive-ın öz hesabıdır.</summary>
public sealed record DriveUploadResult(string FileId, string? Md5Checksum);
