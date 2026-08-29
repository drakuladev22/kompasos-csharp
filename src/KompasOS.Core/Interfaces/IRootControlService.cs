using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 6 — Root Control Center. Yalnız <see cref="Permission.CanManageSystemLimits"/>
/// icazəsi olan aktor (yəni yalnız Root) dəyərləri dəyişə bilər.
/// <remarks>
/// <b>Batch B refactor:</b> hazırda <c>Get/Set</c> yalnız <c>key</c> üzərindən oxuyur —
/// başqa tenant-ın Root konfiqurasiyası leak edə bilər (bax TENANT_ISOLATION_ANALYSIS §2.2).
/// Metodlar <see cref="KompasOS.Core.Domain.Auth.TenantScope"/> parametrini məcburi qəbul edəcək
/// və sorğuya <c>AND tenant_id = @t</c> filter əlavə olunacaq.
/// </remarks>
/// </summary>
public interface IRootControlService
{
    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default);
}
