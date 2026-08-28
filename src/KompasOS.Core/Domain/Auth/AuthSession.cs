using System;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Admin/Kamera sessiyasının müddət idarəsi — SPEC SEC-011.
/// Python <c>domain/entities/auth_session.py</c> köçürməsi.
/// <para>
/// <b>Açıq token BURADA SAXLANMIR</b> — yalnız <see cref="TokenHash"/> (SHA-256).
/// Açıq token yalnız GUI yaddaşında yaşayır və <c>SessionManagementUseCase.Issue</c>-nun
/// qaytardığı bir dəfəlik dəyərdir.
/// </para>
/// <para>
/// <b>Absolute expiry entity-də qorunur (SPEC SEC-011):</b> hərəkətsizlik pəncərəsi
/// UZANA bilər, MÜTLƏQ tavan İSƏ HEÇ VAXT. <see cref="Touch"/> bunu
/// <c>Min(namizəd, AbsoluteExpiry)</c> ilə RİYAZİ olaraq mümkünsüz edir —
/// use case səviyyəsində "unutma" ilə pozula bilməz.
/// </para>
/// </summary>
public sealed class AuthSession
{
    public AuthSession(
        Guid id,
        Guid tenantId,
        Guid userId,
        string tokenHash,
        SessionContext context,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        DateTimeOffset lastSeenAt,
        DateTimeOffset absoluteExpiry,
        DateTimeOffset? revokedAt = null,
        Guid? revokedBy = null,
        string? revocationReason = null,
        string? machineName = null,
        string? ipAddress = null)
    {
        RequireUtc(issuedAt, nameof(issuedAt));
        RequireUtc(expiresAt, nameof(expiresAt));
        RequireUtc(lastSeenAt, nameof(lastSeenAt));
        RequireUtc(absoluteExpiry, nameof(absoluteExpiry));
        if (revokedAt is DateTimeOffset r) RequireUtc(r, nameof(revokedAt));

        if (expiresAt > absoluteExpiry)
            throw new InvalidOperationException(
                "Sessiyanın hərəkətsizlik həddi mütləq həddi keçə bilməz.");

        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new ArgumentException("Token hash boş ola bilməz.", nameof(tokenHash));

        Id = id;
        TenantId = tenantId;
        UserId = userId;
        TokenHash = tokenHash;
        Context = context;
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        LastSeenAt = lastSeenAt;
        AbsoluteExpiry = absoluteExpiry;
        RevokedAt = revokedAt;
        RevokedBy = revokedBy;
        RevocationReason = revocationReason;
        MachineName = machineName;
        IpAddress = ipAddress;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid UserId { get; }
    public string TokenHash { get; }
    public SessionContext Context { get; }
    public DateTimeOffset IssuedAt { get; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset LastSeenAt { get; private set; }
    public DateTimeOffset AbsoluteExpiry { get; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public Guid? RevokedBy { get; private set; }
    public string? RevocationReason { get; private set; }
    public string? MachineName { get; }
    public string? IpAddress { get; }

    public bool IsRevoked => RevokedAt is not null;

    /// <summary>Sessiya bu an etibarlıdırmı (ləğv edilməyib, iki müddət də keçməyib).</summary>
    public bool IsValid(DateTimeOffset nowUtc)
    {
        RequireUtc(nowUtc, nameof(nowUtc));
        if (IsRevoked) return false;
        if (nowUtc >= AbsoluteExpiry) return false;
        return nowUtc < ExpiresAt;
    }

    /// <summary>
    /// Hərəkətsizlik pəncərəsini UZADIR — AbsoluteExpiry-ni ƏSLA UZATMIR.
    /// Kontekstin idle timeout-u yoxdursa (Camera Dashboard) SÜKUTLA HEÇ NƏ ETMİR.
    /// </summary>
    public void Touch(DateTimeOffset nowUtc, TimeSpan idleTimeout)
    {
        RequireUtc(nowUtc, nameof(nowUtc));
        if (IsRevoked)
            throw new InvalidOperationException("Ləğv edilmiş sessiya uzadıla bilməz.");
        if (!Context.HasIdleTimeout()) return;

        LastSeenAt = nowUtc;
        // KRİTİK SƏTİR — SPEC SEC-011: namizəd AbsoluteExpiry-ni riyazi olaraq keçə bilmir.
        var candidate = nowUtc + idleTimeout;
        ExpiresAt = candidate > AbsoluteExpiry ? AbsoluteExpiry : candidate;
    }

    /// <summary>
    /// Sessiyanı ləğv edir (öz çıxışı və ya admin uzaqdan). İdempotent —
    /// artıq ləğv edilmiş sessiyada təkrar çağırış sükutla keçilir.
    /// </summary>
    public void Revoke(Guid? revokedBy, string reason, DateTimeOffset nowUtc)
    {
        RequireUtc(nowUtc, nameof(nowUtc));
        if (IsRevoked) return;
        RevokedAt = nowUtc;
        RevokedBy = revokedBy;
        RevocationReason = string.IsNullOrWhiteSpace(reason) ? "Səbəb göstərilmədi" : reason.Trim();
    }

    private static void RequireUtc(DateTimeOffset value, string field)
    {
        if (value.Offset != TimeSpan.Zero)
            throw new ArgumentException($"'{field}' UTC olmalıdır.", field);
    }
}

/// <summary>
/// <c>auth_sessions.context</c> CHECK-i ilə eyni üç dəyər (SPEC §17b).
/// KIOSK bu use case-dən sessiya almır — SEC-011: "hər əməliyyat üçün PIN, sessiya yoxdur".
/// </summary>
public enum SessionContext
{
    AdminPanel = 0,
    CameraDashboard = 1,
    Kiosk = 2,
}

public static class SessionContextExtensions
{
    /// <summary>
    /// Hərəkətsizlik pəncərəsi bu kontekstə aiddirmi.
    /// Camera Dashboard-da YOX (SPEC SEC-011: operator ekrana baxır, klikləmir).
    /// </summary>
    public static bool HasIdleTimeout(this SessionContext context) => context == SessionContext.AdminPanel;
}
