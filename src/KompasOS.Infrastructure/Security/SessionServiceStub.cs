using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// CSHARP-1 baseline stub. Tam sessiya profil məntiqi CSHARP-3 FAZA 4-də.
/// </summary>
public sealed class SessionServiceStub : ISessionService
{
    private readonly ILogger<SessionServiceStub> _log;
    public SessionServiceStub(ILogger<SessionServiceStub> log) => _log = log;

    public Guid? CurrentUserId { get; private set; }
    public SessionProfile? CurrentProfile { get; private set; }

    public Task<SessionHandle> StartAsync(Guid userId, SessionProfile profile, CancellationToken cancellationToken = default)
    {
        CurrentUserId = userId;
        CurrentProfile = profile;
        var absolute = profile switch
        {
            SessionProfile.AdminPanel => TimeSpan.FromHours(8),
            SessionProfile.CameraDashboard => TimeSpan.FromHours(12),
            SessionProfile.Kiosk => TimeSpan.Zero,
            _ => TimeSpan.FromHours(1)
        };
        var handle = new SessionHandle(Guid.NewGuid(), DateTimeOffset.UtcNow, absolute);
        _log.LogInformation("Session başladı (stub): user={User}, profile={Profile}, absolute={Timeout}", userId, profile, absolute);
        return Task.FromResult(handle);
    }

    public Task EndAsync(CancellationToken cancellationToken = default)
    {
        CurrentUserId = null;
        CurrentProfile = null;
        return Task.CompletedTask;
    }
}
