using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;   // IServerClock
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// FAZA 6 / Y-06 — SEC-011 sessiya müddəti idarəsinin İŞLƏK implementasiyası.
///
/// <para>
/// <b>Nə sınmışdı:</b> yeganə <see cref="ISessionManager"/> impl-i
/// <c>InMemorySessionManager</c> idi — proses yaddaşı, sabit kodlanmış müddətlər və
/// produksiyada SIFIR çağıran. Yəni admin paneli sessiyası nə yaradılır, nə yoxlanılırdı:
/// açıq qalmış panel əbədi açıq qalırdı, uzaqdan ləğv mümkün deyildi və
/// <c>ADMIN_PANEL_SESSION_*</c> Root parametrləri ölü idi.
/// </para>
///
/// <para>
/// <b>Üç fərq (InMemory-dən):</b>
/// <list type="number">
/// <item>Vəziyyət <c>kompasos.auth_sessions</c>-dadır — çoxterminallı mühitdə uzaqdan ləğv
///       işləyir və restart sessiyaları sükutla «yox» etmir.</item>
/// <item>Müddətlər <c>system_limits</c>-dən oxunur (Root parametri), sabit deyil.</item>
/// <item>Vaxt <see cref="IServerClock"/>-dan gəlir — lokal saatı geri çevirməklə sessiyanı
///       əbədiləşdirmək mümkün deyil.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Vaxt etibarı — asimmetrik qərar (qəsdən):</b>
/// <list type="bullet">
/// <item><b>Issue</b> <c>Untrusted</c> saatda RƏDD edilir: mütləq tavan etibarsız vaxtdan
///       hesablansaydı, sessiya nəzərdə tutulandan qat-qat uzun yaşaya bilərdi.</item>
/// <item><b>Validate</b> <c>Untrusted</c> saatda sessiyanı ETİBARSIZ sayır: müddətin
///       keçmədiyini SÜBUT edə bilmiriksə, keçib saymalıyıq (fail-closed).</item>
/// </list>
/// <c>MonotonicEstimate</c> hər iki halda QƏBUL olunur — o, server vaxtından törənmiş
/// monoton təxmindir; onu rədd etmək qısa şəbəkə kəsintisində bütün istifadəçiləri
/// çıxarardı və nəticədə operatorlar sistemi söndürməyə məcbur olardı.
/// </para>
///
/// <para>
/// <b>Açıq token heç yerə yazılmır</b> — nə bazaya, nə log-a. Yalnız SHA-256 hash-i
/// saxlanılır; log-da isə hash-in ilk 8 simvolu (korrelyasiya üçün, geri çevrilə bilməz).
/// </para>
/// </summary>
public sealed class PersistentSessionManager : ISessionManager
{
    /// <summary>
    /// Sessiya YARADILARKƏN istifadə olunan hədd fallback-ləri. <c>system_limits</c> oxuna
    /// bilmədikdə (DB əlçatmaz) TƏTBİQ OLUNAN, yəni ƏN QISA təhlükəsiz dəyərlərdir —
    /// «oxunmadı, deməli limitsiz» qərarı SEC-011-i ləğv edərdi.
    /// </summary>
    /// <summary>
    /// Fallback — həqiqi mənbə <c>system_limits.ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES</c>.
    /// 2026-09-21: 30 → 15 dəqiqə (sahibin qərarı); kataloq defoltu ilə eyni saxlanılır ki,
    /// limit oxunmayanda davranış Root panelində görünən dəyərdən fərqlənməsin.
    /// </summary>
    public static readonly TimeSpan FallbackAdminIdle = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FallbackAdminAbsolute = TimeSpan.FromHours(8);
    public static readonly TimeSpan FallbackCameraAbsolute = TimeSpan.FromHours(12);

    /// <summary>
    /// Kiosk sessiya İSTİFADƏ ETMİR (SEC-011: «hər əməliyyat üçün PIN, sessiya yoxdur»).
    /// Profil yenə də qəbul olunur ki, çağıran tərəf xüsusi hal yazmasın — sadəcə
    /// növbə uzunluğuna bərabər mütləq tavan verilir və idle yoxlanmır.
    /// </summary>
    public static readonly TimeSpan FallbackKioskAbsolute = TimeSpan.FromHours(12);

    private readonly IAuthSessionStore _store;
    private readonly ISystemLimits _limits;
    private readonly IServerClock _clock;
    private readonly IAmbientTenantContext _ambient;
    private readonly ILogger<PersistentSessionManager> _log;

    /// <param name="ambient">
    /// <c>ValidateAsync</c>/<c>TouchAsync</c>/<c>RevokeAsync</c> yalnız TOKEN alır — token isə
    /// kirayəçini daşımır (qəsdən: token opaque olmalıdır, içindən tenant çıxarmaq onu
    /// məlumat daşıyıcısına çevirərdi). Sətri tapmaq üçün lazım olan tenant kontekstini
    /// aktiv sessiyadan bu port verir. Kontekst yoxdursa əməliyyat FAIL-CLOSED dayanır —
    /// «tenant bilinmir, deməli hər yerdə axtaraq» RLS-i mənasız edərdi.
    /// </param>
    public PersistentSessionManager(
        IAuthSessionStore store,
        ISystemLimits limits,
        IServerClock clock,
        IAmbientTenantContext ambient,
        ILogger<PersistentSessionManager> log)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<IssuedSession> IssueAsync(
        Guid tenantId,
        Guid employeeId,
        SessionProfile profile,
        string? ipAddress = null,
        string? deviceUuid = null,
        CancellationToken cancellationToken = default)
    {
        var (now, trust) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException(
                "Server vaxtı etibarlı deyil — sessiya yaradıla bilmədi (SEC-011). "
                + "Etibarsız vaxtdan hesablanan mütləq tavan sessiyanı nəzərdə tutulandan "
                + "uzun yaşadardı.");

        var nowUtc = now.ToUniversalTime();
        var (idle, absolute) = await ResolveTimeoutsAsync(tenantId, profile, cancellationToken).ConfigureAwait(false);

        var token = GenerateToken();
        var hash = HashToken(token);
        var absoluteExpiry = nowUtc + absolute;

        // İlk `expires_at`: idle pəncərəsi varsa ondan, yoxdursa mütləq tavandan.
        // Hər iki halda `AuthSession` konstruktoru `expiresAt <= absoluteExpiry`
        // invariantını ayrıca zorlayır.
        var expiresAt = idle > TimeSpan.Zero
            ? Min(nowUtc + idle, absoluteExpiry)
            : absoluteExpiry;

        var session = new AuthSession(
            id: Guid.NewGuid(),
            tenantId: tenantId,
            userId: employeeId,
            tokenHash: hash,
            context: ToContext(profile),
            issuedAt: nowUtc,
            expiresAt: expiresAt,
            lastSeenAt: nowUtc,
            absoluteExpiry: absoluteExpiry,
            machineName: SafeMachineName(),
            ipAddress: ipAddress);

        await _store.SaveAsync(session, cancellationToken).ConfigureAwait(false);

        _log.LogInformation(
            "SESSION_ISSUED sid={Sid} emp={Emp} profile={Profile} idle={Idle} absolute={Absolute} device={Device}",
            session.Id, employeeId, profile, idle, absolute, deviceUuid ?? "(yoxdur)");

        return new IssuedSession(
            Token: token,
            SessionId: session.Id,
            EmployeeId: employeeId,
            TenantId: tenantId,
            Profile: profile,
            IssuedAtUtc: nowUtc,
            AbsoluteExpiryUtc: absoluteExpiry,
            IdleTimeout: idle);
    }

    public async Task<SessionSnapshot?> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(token, cancellationToken).ConfigureAwait(false);
        if (found is null) return null;

        var (now, trust) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // Fail-closed: müddətin KEÇMƏDİYİNİ sübut edə bilmiriksə, keçib sayırıq.
            _log.LogWarning("SESSION_INVALID_UNTRUSTED_CLOCK sid={Sid}", found.Id);
            return null;
        }

        var nowUtc = now.ToUniversalTime();
        if (!found.IsValid(nowUtc))
        {
            _log.LogInformation(
                "SESSION_EXPIRED sid={Sid} revoked={Revoked} expires={Expires} absolute={Absolute}",
                found.Id, found.IsRevoked, found.ExpiresAt, found.AbsoluteExpiry);
            return null;
        }

        return new SessionSnapshot(
            SessionId: found.Id,
            EmployeeId: found.UserId,
            TenantId: found.TenantId,
            Profile: ToProfile(found.Context),
            IssuedAtUtc: found.IssuedAt,
            LastActivityUtc: found.LastSeenAt,
            AbsoluteExpiryUtc: found.AbsoluteExpiry);
    }

    /// <summary>
    /// <see cref="ValidateAsync"/> ilə EYNİ qaydalar, lakin «niyə etibarsız» cavabı ilə.
    /// Sətir tapılmadısa və ya saat təsdiqlənmədisə — <see cref="SessionCheck.Unknown"/>:
    /// hər ikisi ƏTRAF mühitin halıdır (RLS konteksti, NTP), sessiyanın özü haqqında qəti
    /// fakt deyil. Qəti olan yalnız bazadakı sətrin öz vəziyyətidir.
    /// </summary>
    public async Task<SessionCheck> CheckAsync(string token, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(token, cancellationToken).ConfigureAwait(false);
        if (found is null) return SessionCheck.Unknown;

        if (found.IsRevoked)
        {
            _log.LogInformation("SESSION_REVOKED_DETECTED sid={Sid} reason={Reason}",
                found.Id, found.RevocationReason);
            return SessionCheck.Revoked;
        }

        var (now, trust) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            _log.LogWarning("SESSION_CHECK_UNTRUSTED_CLOCK sid={Sid}", found.Id);
            return SessionCheck.Unknown;
        }

        if (!found.IsValid(now.ToUniversalTime()))
        {
            _log.LogInformation(
                "SESSION_EXPIRED sid={Sid} expires={Expires} absolute={Absolute}",
                found.Id, found.ExpiresAt, found.AbsoluteExpiry);
            return SessionCheck.Expired;
        }

        return SessionCheck.Valid;
    }

    public async Task TouchAsync(string token, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(token, cancellationToken).ConfigureAwait(false);
        if (found is null) return;

        var (now, trust) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted) return;

        var nowUtc = now.ToUniversalTime();

        // Vaxtı KEÇMİŞ sessiyanı «toxunmaqla» dirçəltmək olmaz — əks halda arxa fonda
        // dövri ping edən ekran sessiyanı əbədi saxlayardı.
        if (!found.IsValid(nowUtc)) return;

        var (idle, _) = await ResolveTimeoutsAsync(found.TenantId, ToProfile(found.Context), cancellationToken)
            .ConfigureAwait(false);

        var before = found.ExpiresAt;
        found.Touch(nowUtc, idle);   // aqreqat AbsoluteExpiry-ni RİYAZİ olaraq keçə bilmir
        if (found.ExpiresAt == before && found.LastSeenAt != nowUtc) return;

        await _store.SaveAsync(found, cancellationToken).ConfigureAwait(false);
    }

    public async Task RevokeAsync(string token, string? reason = null, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(token, cancellationToken).ConfigureAwait(false);
        if (found is null) return;                 // idempotent
        if (found.IsRevoked) return;

        var (now, trust) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        // Ləğv vaxtın etibarına BAĞLI DEYİL: «çıxış et» əmri hər halda icra olunmalıdır.
        // Etibarsız saatda belə sətri ləğv işarələmək, açıq qoymaqdan təhlükəsizdir.
        var nowUtc = trust == TimeTrustLevel.Untrusted
            ? DateTimeOffset.UtcNow
            : now.ToUniversalTime();

        found.Revoke(revokedBy: found.UserId, reason: reason ?? "USER_LOGOUT", nowUtc: nowUtc);
        await _store.SaveAsync(found, cancellationToken).ConfigureAwait(false);

        _log.LogInformation("SESSION_REVOKED sid={Sid} reason={Reason}", found.Id, reason ?? "USER_LOGOUT");
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    /// <summary>
    /// Token hash-ə görə sessiya — AKTİV kirayəçi kontekstində.
    /// <para>
    /// Kontekst yoxdursa <c>null</c> qaytarılır və səbəb loglanır. Bu, çağıran üçün
    /// «sessiya etibarsızdır» deməkdir — yəni fail-closed: tenant bilinmədən sətri
    /// tapmağa çalışmaq RLS filtrini keçmək cəhdi olardı.
    /// </para>
    /// </summary>
    private Task<AuthSession?> FindAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token)) return Task.FromResult<AuthSession?>(null);

        var tenant = _ambient.Current;
        if (tenant is null)
        {
            _log.LogWarning("SESSION_LOOKUP_NO_TENANT — {Reason}", _ambient.UnavailableReasonAz);
            return Task.FromResult<AuthSession?>(null);
        }

        return _store.GetByTokenHashAsync(tenant.TenantId, HashToken(token), ct);
    }

    private async Task<(TimeSpan Idle, TimeSpan Absolute)> ResolveTimeoutsAsync(
        Guid tenantId, SessionProfile profile, CancellationToken ct)
    {
        // Kirayəçi kontekstsiz (Guid.Empty) oxu Root scope-a düşür — vendor defoltu.
        var scope = TenantScope.FromTenantId(tenantId);

        try
        {
            return profile switch
            {
                SessionProfile.AdminPanel => (
                    TimeSpan.FromMinutes(await _limits
                        .GetIntAsync(scope, SystemLimitKey.AdminPanelSessionIdleTimeoutMinutes, ct)
                        .ConfigureAwait(false)),
                    TimeSpan.FromHours(await _limits
                        .GetIntAsync(scope, SystemLimitKey.AdminPanelSessionAbsoluteTimeoutHours, ct)
                        .ConfigureAwait(false))),

                // Kamera paneli: idle YOXDUR (operator ekrana baxır, klikləmir — SEC-011).
                SessionProfile.CameraDashboard => (
                    TimeSpan.Zero,
                    TimeSpan.FromHours(await _limits
                        .GetIntAsync(scope, SystemLimitKey.CameraDashboardSessionAbsoluteTimeoutHours, ct)
                        .ConfigureAwait(false))),

                _ => (TimeSpan.Zero, FallbackKioskAbsolute),
            };
        }
        catch (Exception ex)
        {
            // Fail-SHORT (fail-open deyil): limit oxuna bilmirsə ƏN QISA təhlükəsiz dəyər.
            _log.LogWarning(ex,
                "SESSION_LIMITS_UNAVAILABLE profile={Profile} — fallback müddətlər tətbiq olunur.", profile);
            return profile switch
            {
                SessionProfile.AdminPanel => (FallbackAdminIdle, FallbackAdminAbsolute),
                SessionProfile.CameraDashboard => (TimeSpan.Zero, FallbackCameraAbsolute),
                _ => (TimeSpan.Zero, FallbackKioskAbsolute),
            };
        }
    }

    internal static SessionContext ToContext(SessionProfile p) => p switch
    {
        SessionProfile.AdminPanel => SessionContext.AdminPanel,
        SessionProfile.CameraDashboard => SessionContext.CameraDashboard,
        SessionProfile.Kiosk => SessionContext.Kiosk,
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, "Naməlum sessiya profili."),
    };

    internal static SessionProfile ToProfile(SessionContext c) => c switch
    {
        SessionContext.AdminPanel => SessionProfile.AdminPanel,
        SessionContext.CameraDashboard => SessionProfile.CameraDashboard,
        SessionContext.Kiosk => SessionProfile.Kiosk,
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Naməlum sessiya konteksti."),
    };

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;

    /// <summary>32 bayt = 256 bit entropiya — Python <c>secrets.token_urlsafe(32)</c> ekvivalenti.</summary>
    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// Maşın adı diaqnostika üçündür; alınmasa sessiya YARADILMALIDIR — ad olmadığı üçün
    /// girişi bloklamaq mütənasib deyil.
    /// </summary>
    private static string? SafeMachineName()
    {
        try { return Environment.MachineName; }
        catch (InvalidOperationException) { return null; }
    }
}
