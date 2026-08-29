using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Vendor DB-dəki <c>kompasos.app_versions</c> (və ya release feed) üçün
/// oxu portu — auto-update klienti bunu sorğulayır.
/// <para>
/// <see cref="KompasOS.Core.UseCases.IAppVersionStore"/>-dan AYRI: o birisi Master Panel-dən
/// canary rollout yaradan yazma portudur; bu birisi klient tərəfindən yeni signed
/// release manifest-ini oxumaq üçündür. Vəzifə ayrılığı struktur zəmanətlərin
/// (CLAUDE.md §5) davamıdır — vendor panelin write səlahiyyəti klientin oxu
/// səlahiyyəti ilə eyni port arxasında qarışdırılmır.
/// </para>
/// </summary>
public interface IUpdateManifestStore
{
    /// <summary>
    /// Cari tenant üçün ən son publish olunmuş və rollback edilməmiş versiyanı qaytarır.
    /// Yenilik yoxdursa <c>null</c>.
    /// </summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<UpdateManifest?> GetLatestForTenantAsync(Guid tenantId, string currentVersion, CancellationToken cancellationToken = default);
}

/// <summary>Release manifest — signed exe-nin endirmə linki və gözlənilən SHA-256.</summary>
public sealed record UpdateManifest(
    string Version,
    Uri DownloadUrl,
    string Sha256,
    DateTimeOffset PublishedAtUtc);
