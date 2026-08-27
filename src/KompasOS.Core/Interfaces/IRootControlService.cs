using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 6 — Root Control Center. Yalnız <see cref="Permission.CanManageSystemLimits"/>
/// icazəsi olan aktor (yəni yalnız Root) dəyərləri dəyişə bilər.
/// </summary>
public interface IRootControlService
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default);
}
