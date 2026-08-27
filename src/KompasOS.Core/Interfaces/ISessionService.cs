using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC-də sessiya profilləri: ADMIN_PANEL (30dq idle / 8s mütləq),
/// CAMERA_DASHBOARD (12s mütləq, idle YOX), KIOSK (sessiya YOX — hər əməliyyat PIN).
/// Tam üzvləri CSHARP-3 FAZA 4-də doldurulur.
/// </summary>
public interface ISessionService
{
    Guid? CurrentUserId { get; }
    SessionProfile? CurrentProfile { get; }

    Task<SessionHandle> StartAsync(Guid userId, SessionProfile profile, CancellationToken cancellationToken = default);
    Task EndAsync(CancellationToken cancellationToken = default);
}

public enum SessionProfile
{
    AdminPanel = 0,
    CameraDashboard = 1,
    Kiosk = 2
}

public sealed record SessionHandle(Guid SessionId, DateTimeOffset StartedAt, TimeSpan AbsoluteTimeout);
