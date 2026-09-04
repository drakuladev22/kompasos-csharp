using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// BİR tenant üçün qurulmuş, hazır Drive qrafı.
///
/// <para>
/// <b>Niyə belə bir «scope» tipi lazımdır:</b> Drive zəncirinin yarısı (növbə, provider fabriki,
/// yükləmə işçisi, kvota monitoru, hesabat naşiri) konstruktorda <see cref="TenantScope"/> +
/// <c>tenantId</c> tələb edir — bunlar RUNTIME datasıdır, DI konteynerinin qura biləcəyi
/// singleton asılılıqları deyil. Hər çağırış yerində qrafı əl ilə qurmaq həmin quruluşu 5-6
/// yerdə təkrarlamaq və birində parametr unudulanda sükutla səhv tenant-a yazmaq demək olardı.
/// </para>
///
/// <para>
/// <b>Ömür idarəsi:</b> obyekt <see cref="IDriveScopeFactory"/>-yə MƏXSUSDUR və tenant başına
/// keşlənir. <see cref="IDisposable"/> QƏSDƏN implement edilmir — çağıran onu <c>using</c>-ə
/// salsaydı, paylaşılan HTTP klientini və SQLite bağlantısını başqa istifadəçilərin altından
/// bağlayardı. Bütün resurslar fabrik atılanda azad olunur.
/// </para>
/// </summary>
public interface IDriveScope
{
    TenantScope Scope { get; }

    Guid TenantId { get; }

    /// <summary>Offline-a davamlı yükləmə növbəsi — UI cərimə/sənəd faylını BURA qoyur.</summary>
    IEvidenceUploadQueue Queue { get; }

    /// <summary>Oxuma üçün provider (arxivlənmiş bağlantı da daxil).</summary>
    IDriveProviderFactory Providers { get; }

    /// <summary>Aylıq hesabatın Drive-a yerləşdirilməsi və paylaşılması.</summary>
    IMonthlyFineReportPublisher Reports { get; }

    /// <summary>Bir yükləmə dövrəsi. Arxa-fon xidməti və diaqnostika ekranı EYNİ metodu çağırır —
    /// «testdə başqa, istehsalatda başqa yol» vəziyyəti yaranmasın.</summary>
    Task<UploadRunReport> RunUploadCycleAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Kvota yoxlaması — gündəlik planlayıcı üçün.</summary>
    Task<QuotaCheckResult> CheckQuotaAsync(DateTimeOffset nowUtc, CancellationToken ct = default);
}

/// <summary>
/// Per-tenant Drive qrafını quran fabrik. <b>Bu, singleton kimi qeydiyyatdan keçir</b> —
/// tenant-siz asılılıqları (repozitoriya, OAuth mənbəyi, şəkil keşi, bildiriş kanalı, istinad
/// yazıcısı) konstruktorda alır, tenant-dan asılı hissəni isə <see cref="Create"/> anında qurur.
/// </summary>
public interface IDriveScopeFactory
{
    /// <summary>
    /// Verilmiş tenant üçün qraf. Eyni tenant üçün təkrar çağırış EYNİ obyekti qaytarır:
    /// hər çağırışda yeni SQLite bağlantısı və yeni HTTP klienti yaratmaq həm resurs sızması,
    /// həm də növbənin tək-yazıcı intizamının pozulması olardı.
    /// </summary>
    IDriveScope Create(TenantScope scope, Guid tenantId);

    /// <summary>
    /// Aktiv sessiyanın tenant-ı üçün qraf; aktiv tenant yoxdursa <c>null</c>.
    /// <para>
    /// <b><c>null</c> istisna DEYİL:</b> login olunmamış və ya Root cross-tenant sessiya normal
    /// haldır. Çağıran <c>null</c>-u görüb <see cref="IAmbientTenantContext.UnavailableReasonAz"/>
    /// səbəbini göstərməli/loglamalıdır — sükutla dayanmamalıdır.
    /// </para>
    /// </summary>
    IDriveScope? CreateForCurrentTenant();
}

/// <summary>
/// Aylıq hesabatın alıcıları — <c>kompasos.employees.notification_email</c> mənbəyi.
/// </summary>
/// <param name="Emails">Paylaşıla biləcək ünvanlar (təkrarsız).</param>
/// <param name="MissingEmailNames">
/// E-poçtu QEYDƏ ALINMAMIŞ işçilərin adları. <b>Sükutla atılmır:</b> «hamısına göndərildi»
/// mesajı bu işçilərin hesabatı heç vaxt görməyəcəyini gizlətməməlidir — HR onların ünvanını
/// əlavə etməlidir.
/// </param>
public sealed record ReportRecipients(
    IReadOnlyList<string> Emails,
    IReadOnlyList<string> MissingEmailNames);

/// <summary>Aylıq hesabatın kimlərlə paylaşılacağını oxuyan port.</summary>
public interface IReportRecipientDirectory
{
    /// <summary>
    /// Aktiv işçilərin bildiriş ünvanları.
    /// <para>
    /// <paramref name="storeIds"/>: <c>null</c> → tenant-in bütün mağazaları; dolu siyahı →
    /// yalnız həmin mağazaların işçiləri. Siyahı olması ŞƏRTDİR, tək <c>Guid?</c> KİFAYƏT ETMİR:
    /// hesabat BREND üzrə (bir neçə filial) çıxarıla bilir və o faylın paylaşıldığı adamlar
    /// faylın İÇİNDƏKİ adamlarla eyni dəst olmalıdır. Tək id ilə brend hesabatı məcburən
    /// «null = hamısı»-ya düşərdi və Excel faylı brendə aid OLMAYAN işçilərlə də paylaşılardı —
    /// bu, başqa filialın maaş/cərimə datasının sızmasıdır.
    /// </para>
    /// <para><b>BOŞ siyahı «hamısı» deyil</b> — heç kim deməkdir (bax
    /// <see cref="IMonthlyReportFactsProvider"/>-dəki eyni müqavilə).</para>
    /// </summary>
    Task<ReportRecipients> GetActiveRecipientsAsync(
        TenantScope scope, Guid tenantId, IReadOnlyCollection<Guid>? storeIds, CancellationToken ct = default);
}
