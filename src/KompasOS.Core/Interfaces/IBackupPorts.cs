using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 7 — mövcud nüsxə sətirlərinin siyahısı (<c>backup_records</c>).</summary>
public interface IBackupCatalog
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default);

    Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(TenantScope tenantScope, int limit, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAvailableAsync(tenantScope?.TenantId ?? Guid.Empty, limit, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// Ehtiyat nüsxənin İCRASI — şirkətin məlumatını fayla çıxarmaq və faylı yoxlamaq.
///
/// <para>
/// <b>Əvvəlki port saxta idi (canlı QA, 2026-09-27):</b> <c>CreateAsync</c> yalnız
/// <c>pending://</c> sətri yazırdı, <c>RestoreAsync</c> isə yalnız <c>restored_at</c>-ı
/// möhürləyirdi — heç bir məlumat nə yazılır, nə geri qaytarılırdı. İndi yaratma faktiki
/// faylı yazır, oxuyub yoxlayır və yalnız bundan sonra sətir yaradır. Bərpa yeni bazaya
/// yükləmə kimi növbəti mərhələdədir — saxta «bərpa» yolu silinib.
/// </para>
/// </summary>
public interface IBackupOperations
{
    /// <summary>
    /// Şirkətin bütün məlumatını şifrəli fayla yazır, faylı yoxlayır və sətri qeyd edir.
    /// Nüsxə bu kompüterdən alınır — qovluq buradan əlçatan olmalıdır.
    /// </summary>
    /// <exception cref="BackupNotConfiguredException">Quraşdırılmayıb.</exception>
    /// <exception cref="BackupFolderUnavailableException">Qovluq bu kompüterdən əlçatan deyil.</exception>
    /// <exception cref="BackupAlreadyRunningException">Başqa kompüter hazırda nüsxə alır.</exception>
    Task<BackupRecord> CreateAsync(TenantScope tenantScope, BackupType backupType, CancellationToken ct = default);

    /// <summary>
    /// Faylı bərpa şifrəsi ilə TAM yoxlayır: açır, hər cədvəlin yoxlama cəmini və sətir sayını
    /// manifestlə tutuşdurur. Heç nə yazmır.
    /// </summary>
    /// <exception cref="BackupWrongPasswordException">Şifrə bu nüsxəni açmır.</exception>
    Task<BackupVerification> VerifyAsync(
        TenantScope tenantScope, BackupRecord record, string recoveryPassword, CancellationToken ct = default);

    /// <summary>
    /// Faylların bu kompüterdən görünüb-görünmədiyi və ölçüsü (şifrəsiz, sürətli yoxlama).
    /// Siyahı ekranı üçündür — tam yoxlama <see cref="VerifyAsync"/>-dir.
    /// <para>
    /// <b>Asinxron və vaxt həddilidir:</b> əlçatmaz şəbəkə qovluğunda (<c>\\server\paylaşım</c>)
    /// hər fayl yoxlaması onlarla saniyə gözləyə bilər — ekran donmamalıdır.
    /// </para>
    /// </summary>
    Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(
        IReadOnlyList<BackupRecord> records, CancellationToken ct = default);
}

/// <summary>
/// Ehtiyat nüsxənin QURAŞDIRILMASI — qovluq və açar cütü.
/// </summary>
public interface IBackupSetup
{
    /// <summary>Şirkətin quraşdırması; quraşdırılmayıbsa <c>null</c>.</summary>
    Task<BackupSettings?> GetSettingsAsync(TenantScope tenantScope, CancellationToken ct = default);

    /// <summary>
    /// İlk quraşdırma: açar cütü yaradılır, gizli açar bərpa şifrəsi ilə qorunur.
    /// Artıq quraşdırılıbsa istisna — mövcud açarı sükutla əvəzləmək köhnə nüsxələri
    /// açılmaz edərdi.
    /// </summary>
    Task<BackupSettings> ConfigureAsync(
        TenantScope tenantScope, string folderPath, string recoveryPassword, Guid actorId, CancellationToken ct = default);

    /// <summary>Yalnız qovluq dəyişir (açar eyni qalır).</summary>
    Task<BackupSettings> ChangeFolderAsync(
        TenantScope tenantScope, string folderPath, Guid actorId, CancellationToken ct = default);

    /// <summary>
    /// Bərpa şifrəsini dəyişir — EYNİ gizli açar yeni şifrə ilə yenidən qorunur. Baza sağ
    /// olduqca yeni şifrə köhnə nüsxələri də açır.
    /// </summary>
    /// <exception cref="BackupWrongPasswordException">Cari şifrə səhvdir.</exception>
    Task ChangePasswordAsync(
        TenantScope tenantScope, string currentPassword, string newPassword, Guid actorId, CancellationToken ct = default);

    /// <summary>Qovluq bu kompüterdən əlçatandırmı (mövcuddur və yazıla bilir). Vaxt həddilidir.</summary>
    Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default);
}

/// <summary>Şirkətin nüsxə quraşdırması + sonuncu nəticə.</summary>
public sealed record BackupSettings(
    Guid TenantId,
    string FolderPath,
    string KeyFingerprint,
    DateTimeOffset ConfiguredAt,
    DateTimeOffset? LastSuccessAt,
    string? LastError,
    DateTimeOffset? LastErrorAt);

/// <summary>Qovluq yoxlamasının nəticəsi; <paramref name="Problem"/> istifadəçi dilindədir.</summary>
public sealed record BackupFolderProbe(bool IsWritable, string? Problem);

public enum BackupFileState
{
    /// <summary>Fayl var və ölçüsü qeydlə uyğundur.</summary>
    Present = 0,
    /// <summary>Fayl bu kompüterdən görünmür (başqa kompüterin diski və ya silinib).</summary>
    Missing = 1,
    /// <summary>Fayl var, amma ölçüsü qeyddən fərqlidir — zədələnib.</summary>
    SizeMismatch = 2,
    /// <summary>Köhnə saxta sətir (<c>pending://</c>) — faylı heç vaxt olmayıb.</summary>
    NeverWritten = 3,
}

/// <summary>Tam yoxlamanın nəticəsi.</summary>
/// <summary>
/// Nüsxədən YENİ bazaya bərpa — faylın bərpa şifrəsi ilə açılması, hədəfdə sxemin qurulması,
/// məlumatın yüklənməsi və bütövlüyün yoxlanması.
/// <para>
/// <b>Niyə yalnız boş hədəf:</b> mövcud bazanın üstünə yazmaq (hətta eyni şirkətin) hansı
/// sətrin «daha doğru» olduğunu seçmək deməkdir — audit-kritik cədvəllərdə (cərimə, audit,
/// məzuniyyət) bu, sükutla birləşdirmədir və CLAUDE.md onu qadağan edir. Boş bazaya yükləmə
/// isə köhnə bazanı toxunulmaz saxlayır: bərpa uğursuz olsa belə heç nə itmir.
/// </para>
/// <para>
/// <b>Səlahiyyət = fayl + bərpa şifrəsi.</b> Port login tələb etmir, çünki bərpa məhz əsas
/// baza sıradan çıxanda lazımdır və o zaman heç kim daxil ola bilmir.
/// </para>
/// </summary>
public interface IBackupRestore
{
    /// <exception cref="BackupWrongPasswordException">Bərpa şifrəsi faylı açmır.</exception>
    /// <exception cref="BackupException">
    /// Fayl zədəlidir, hədəf boş deyil, sxem uyğun gəlmir və ya yükləmə alınmadı — hədəfdə
    /// heç nə qalmır (bütün yükləmə tək tranzaksiyadadır).
    /// </exception>
    Task<BackupRestoreResult> RestoreAsync(
        string filePath, string recoveryPassword, string targetDsn,
        IProgress<string>? progress = null, CancellationToken ct = default);
}

/// <summary>Bərpanın nəticəsi. <see cref="Pepper"/> və <see cref="SecretKey"/> gizlidir — ToString-də görünmür.</summary>
/// <param name="Notes">Operatorun bilməli olduğu, lakin bərpanı dayandırmayan hallar.</param>
/// <param name="SecretKey">
/// Nüsxəni alan quraşdırmanın sirr açarı (bazadakı şifrəli sirlər onunla açılır). 2026-09-28-dən
/// əvvəlki nüsxələrdə yoxdur.
/// </param>
public sealed record BackupRestoreResult(
    Guid TenantId,
    DateTimeOffset SnapshotAtUtc,
    int TableCount,
    long RowCount,
    RestoredPepper? Pepper,
    IReadOnlyList<string> Notes,
    byte[]? SecretKey = null)
{
    public override string ToString() =>
        $"BackupRestoreResult(tenant={TenantId}, cədvəl={TableCount}, sətir={RowCount}, pepper={(Pepper is null ? "yox" : "var")}, açar={(SecretKey is null ? "yox" : "var")})";
}

/// <summary>
/// Nüsxəyə yazılmış parol/PIN hash pepper-i. Pepper bazada deyil, hər quraşdırmanın şifrəli
/// config-indədir — onsuz yeni kompüterdə bərpa olunmuş bazaya heç kim daxil ola bilməzdi.
/// <para>
/// <b>Niyə record deyil:</b> record-un avtomatik <c>ToString</c>-i dəyəri jurnala və ya xəta
/// mesajına çıxarardı. Bu sinif dəyəri yalnız açıq xassə ilə verir.
/// </para>
/// </summary>
public sealed class RestoredPepper
{
    public RestoredPepper(string? current, string? previous)
    {
        Current = current;
        Previous = previous;
    }

    /// <summary>Hazırkı pepper (<c>HashPepper</c>).</summary>
    public string? Current { get; }

    /// <summary>
    /// Əvvəlki pepper (<c>HashPepperPrevious</c>). <c>null</c> = əvvəlki yoxdur, <c>""</c> =
    /// əvvəlki BOŞ idi (pepper-siz dövrün hash-ları) — fərq qorunmalıdır.
    /// </summary>
    public string? Previous { get; }

    public override string ToString() => "RestoredPepper(gizli)";
}

public sealed record BackupVerification(
    int TableCount,
    long RowCount,
    DateTimeOffset SnapshotAtUtc,
    IReadOnlyList<string> Problems)
{
    public bool IsIntact => Problems.Count == 0;
}

public class BackupException : Exception
{
    public BackupException(string message) : base(message) { }
    public BackupException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Bazada ehtiyat nüsxə cədvəli yoxdur (026 miqrasiyası tətbiq olunmayıb).
/// <para>
/// <b>Niyə ayrıca tip:</b> ekran bu halı «quraşdırılmayıb»dan AYIRMALIDIR. Canlı yoxlama
/// (2026-09-27): ümumi <see cref="BackupException"/> ilə ekran «Quraşdır» düyməsini aktiv
/// göstərirdi, səbəb isə yalnız alt status sətrində idi — istifadəçi qovluq seçib 12
/// simvolluq şifrə yazır və yalnız sonda eyni xətanı alırdı.
/// </para>
/// </summary>
public sealed class BackupSchemaMissingException : BackupException
{
    public BackupSchemaMissingException()
        : base("Bazada ehtiyat nüsxə cədvəli yoxdur — «026-backup-settings.sql» miqrasiyası tətbiq olunmalıdır. " +
               "Bu, bir dəfəlik operator addımıdır; tətbiq olunandan sonra «Yenilə» basın.") { }
}

public sealed class BackupNotConfiguredException : BackupException
{
    public BackupNotConfiguredException()
        : base("Ehtiyat nüsxə quraşdırılmayıb — əvvəlcə qovluq və bərpa şifrəsi təyin edin.") { }
}

public sealed class BackupFolderUnavailableException : BackupException
{
    public BackupFolderUnavailableException(string folder, string problem)
        : base($"Nüsxə qovluğu bu kompüterdən əlçatan deyil ({folder}): {problem}") { }
}

public sealed class BackupAlreadyRunningException : BackupException
{
    public BackupAlreadyRunningException()
        : base("Başqa kompüter hazırda bu şirkətin nüsxəsini alır — bir az sonra yenidən yoxlayın.") { }
}

public sealed class BackupWrongPasswordException : BackupException
{
    public BackupWrongPasswordException()
        : base("Bərpa şifrəsi bu nüsxəni açmır.") { }
}
