using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC Faza 3.4 — 3 profil, hər biri fərqli mütləq/idle taymaut:
/// <list type="bullet">
/// <item><b>AdminPanel:</b> 30 dq idle / 8 saat mütləq</item>
/// <item><b>CameraDashboard:</b> 12 saat mütləq (idle YOX — operator ekrana baxır)</item>
/// <item><b>Kiosk:</b> sessiya YOX (hər əməliyyat üçün PIN)</item>
/// </list>
/// Sessiya-tokeni yalnız RAM-da; şifrəli config-də saxlanmır.
/// </summary>
public sealed class SessionServiceStub : ISessionService
{
    private readonly ILogger<SessionServiceStub> _log;
    private readonly object _gate = new();
    private SessionHandle? _handle;
    private CancellationTokenSource? _absoluteTimeoutCts;

    public SessionServiceStub(ILogger<SessionServiceStub> log) => _log = log;

    public Guid? CurrentUserId { get; private set; }
    public SessionProfile? CurrentProfile { get; private set; }

    public Task<SessionHandle> StartAsync(Guid userId, SessionProfile profile, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            EndInternal();

            var absolute = profile switch
            {
                SessionProfile.AdminPanel => TimeSpan.FromHours(8),
                SessionProfile.CameraDashboard => TimeSpan.FromHours(12),
                SessionProfile.Kiosk => TimeSpan.Zero, // kiosk-da sessiya saxlanmır
                _ => TimeSpan.FromHours(1)
            };

            _handle = new SessionHandle(Guid.NewGuid(), DateTimeOffset.UtcNow, absolute);
            CurrentUserId = userId;
            CurrentProfile = profile;

            if (absolute > TimeSpan.Zero)
            {
                _absoluteTimeoutCts = new CancellationTokenSource(absolute);
                _absoluteTimeoutCts.Token.Register(() =>
                {
                    _log.LogInformation("Sessiya mütləq taymaut ilə bağlandı: user={User}, profile={Profile}", userId, profile);
                    EndInternal();
                });
            }

            _log.LogInformation("Sessiya başladı: user={User}, profile={Profile}, absolute={Timeout}", userId, profile, absolute);
            return Task.FromResult(_handle);
        }
    }

    public Task EndAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) EndInternal();
        return Task.CompletedTask;
    }

    private void EndInternal()
    {
        _handle = null;
        CurrentUserId = null;
        CurrentProfile = null;
        _absoluteTimeoutCts?.Dispose();
        _absoluteTimeoutCts = null;
    }
}
