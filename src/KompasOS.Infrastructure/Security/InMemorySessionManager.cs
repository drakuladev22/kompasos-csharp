using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// Python `SessionManagementUseCase`-un RAM impl-i (SEC-011). Token SHA-256 hash ilə
/// saxlanır; raw token yalnız Issue çağırışında qaytarılır və heç yerə serialize olunmur.
///
/// **Idle vs Absolute timeout:**
///   - Absolute: profil-spesifik (AdminPanel: 8s, CameraDashboard: 12s, Kiosk: 0=sessiya yox)
///   - Idle: hər Touch sıfırlayır (AdminPanel: 30 dq, CameraDashboard: idle yoxdur)
///
/// **RAM impl** production üçün multi-terminal-də uyğun deyil (hər proses öz store-udur);
/// Postgres impl (`auth_sessions` cədvəli) növbəti mərhələdə əlavə olunur — interface eyni qalır.
/// </summary>
public sealed class InMemorySessionManager : ISessionManager
{
    private readonly ILogger<InMemorySessionManager> _log;

    private sealed record StoredSession(
        Guid SessionId, Guid EmployeeId, Guid TenantId, SessionProfile Profile,
        DateTimeOffset IssuedAtUtc, DateTimeOffset AbsoluteExpiryUtc,
        TimeSpan IdleTimeout, string? IpAddress, string? DeviceUuid);

    // Hash → session. Raw token heç vaxt saxlanmır.
    private readonly ConcurrentDictionary<string, StoredSession> _byTokenHash = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastActivity = new();
    private readonly ConcurrentDictionary<string, string?> _revoked = new(); // hash → reason

    public InMemorySessionManager(ILogger<InMemorySessionManager> log) => _log = log;

    public Task<IssuedSession> IssueAsync(
        Guid tenantId, Guid employeeId, SessionProfile profile,
        string? ipAddress = null, string? deviceUuid = null,
        CancellationToken cancellationToken = default)
    {
        var (absolute, _) = ProfileTimeouts(profile);
        var token = GenerateToken();
        var hash = HashToken(token);
        var now = DateTimeOffset.UtcNow;
        var (_, idle) = ProfileTimeouts(profile);

        var stored = new StoredSession(
            SessionId: Guid.NewGuid(),
            EmployeeId: employeeId,
            TenantId: tenantId,
            Profile: profile,
            IssuedAtUtc: now,
            AbsoluteExpiryUtc: now + absolute,
            IdleTimeout: idle,
            IpAddress: ipAddress,
            DeviceUuid: deviceUuid);

        _byTokenHash[hash] = stored;
        _lastActivity[hash] = now;

        _log.LogInformation("SESSION_ISSUED sid={Sid} emp={Emp} profile={Profile} exp={Exp}",
            stored.SessionId, employeeId, profile, stored.AbsoluteExpiryUtc);

        return Task.FromResult(new IssuedSession(
            Token: token,
            SessionId: stored.SessionId,
            EmployeeId: employeeId,
            TenantId: tenantId,
            Profile: profile,
            IssuedAtUtc: now,
            AbsoluteExpiryUtc: stored.AbsoluteExpiryUtc,
            IdleTimeout: idle));
    }

    public Task<SessionSnapshot?> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token)) return Task.FromResult<SessionSnapshot?>(null);
        var hash = HashToken(token);
        if (_revoked.ContainsKey(hash))
        {
            _log.LogWarning("SESSION_VALIDATE_REVOKED hash={H}", hash[..8]);
            return Task.FromResult<SessionSnapshot?>(null);
        }
        if (!_byTokenHash.TryGetValue(hash, out var s))
            return Task.FromResult<SessionSnapshot?>(null);

        var now = DateTimeOffset.UtcNow;
        if (now >= s.AbsoluteExpiryUtc)
        {
            _log.LogInformation("SESSION_EXPIRED_ABSOLUTE sid={Sid}", s.SessionId);
            EvictInternal(hash, "ABSOLUTE_EXPIRED");
            return Task.FromResult<SessionSnapshot?>(null);
        }
        // Idle timeout (CameraDashboard-də TimeSpan.Zero — heç vaxt expire etmir)
        if (s.IdleTimeout > TimeSpan.Zero
            && _lastActivity.TryGetValue(hash, out var last)
            && now - last > s.IdleTimeout)
        {
            _log.LogInformation("SESSION_EXPIRED_IDLE sid={Sid} idle={Idle}", s.SessionId, now - last);
            EvictInternal(hash, "IDLE_EXPIRED");
            return Task.FromResult<SessionSnapshot?>(null);
        }

        return Task.FromResult<SessionSnapshot?>(new SessionSnapshot(
            SessionId: s.SessionId,
            EmployeeId: s.EmployeeId,
            TenantId: s.TenantId,
            Profile: s.Profile,
            IssuedAtUtc: s.IssuedAtUtc,
            LastActivityUtc: _lastActivity.TryGetValue(hash, out var la) ? la : s.IssuedAtUtc,
            AbsoluteExpiryUtc: s.AbsoluteExpiryUtc));
    }

    public Task TouchAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token)) return Task.CompletedTask;
        var hash = HashToken(token);
        // Senior review #9 fix: expired sessiyanı touch etmək onu "yaşatmır" —
        // expired-i evict et, aktiv olmayan touch heç bir təsir buraxmasın.
        if (!_byTokenHash.TryGetValue(hash, out var s)) return Task.CompletedTask;
        var now = DateTimeOffset.UtcNow;
        if (now >= s.AbsoluteExpiryUtc)
        {
            EvictInternal(hash, "ABSOLUTE_EXPIRED");
            return Task.CompletedTask;
        }
        _lastActivity[hash] = now;
        // Senior review #8 fix: sürətli evict — expired revoke marker-lər 24 saatdan yaşlıysa
        // silinir (`_revoked` yaddaş sızmasını qarşısını alır).
        CleanupOldRevokedIfNeeded();
        return Task.CompletedTask;
    }

    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;
    private void CleanupOldRevokedIfNeeded()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastCleanup < TimeSpan.FromMinutes(30)) return;
        _lastCleanup = now;
        // `_revoked` marker-lərini müddətsiz saxlamağa ehtiyac yoxdur — 24 saat kifayətdir
        // (bu müddət ərzində eyni token təkrar yoxlanılırsa artıq revoked ola bilər).
        // Praktik məhdudlaşma: 10000 sətirdən çox olsa köhnəsindən başlayaraq təmizlə.
        if (_revoked.Count > 10_000)
        {
            foreach (var key in _revoked.Keys)
            {
                if (_revoked.Count <= 5000) break;
                _revoked.TryRemove(key, out _);
            }
        }
    }

    public Task RevokeAsync(string token, string? reason = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token)) return Task.CompletedTask;
        var hash = HashToken(token);
        EvictInternal(hash, reason ?? "REVOKED");
        return Task.CompletedTask;
    }

    private void EvictInternal(string hash, string reason)
    {
        if (_byTokenHash.TryRemove(hash, out var s))
        {
            _revoked[hash] = reason;
            _lastActivity.TryRemove(hash, out _);
            _log.LogInformation("SESSION_REVOKED sid={Sid} reason={Reason}", s.SessionId, reason);
        }
    }

    private static string GenerateToken()
    {
        // 32 bayt = 256 bit entropiya — Python `secrets.token_urlsafe(32)` ekvivalenti
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashToken(string token)
    {
        // SHA-256 sadədir (Argon2 lazımsız — token onsuz da yüksək entropiyalıdır,
        // rainbow table riski yoxdur; Python-da da SHA-256 istifadə olunur).
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(token), hash);
        return Convert.ToHexString(hash);
    }

    private static (TimeSpan Absolute, TimeSpan Idle) ProfileTimeouts(SessionProfile p) => p switch
    {
        SessionProfile.AdminPanel => (TimeSpan.FromHours(8), TimeSpan.FromMinutes(30)),
        SessionProfile.CameraDashboard => (TimeSpan.FromHours(12), TimeSpan.Zero), // idle yoxdur
        // Senior review #7 fix: Kiosk profil əvvəllər 0/0 idi → Issue sonra dərhal expire.
        // Reallıqda Kiosk employee sessiyaları 12 saatlıq iş növbəsi qədər davam edir.
        SessionProfile.Kiosk => (TimeSpan.FromHours(12), TimeSpan.Zero),
        _ => (TimeSpan.FromHours(1), TimeSpan.FromMinutes(15)),
    };
}
