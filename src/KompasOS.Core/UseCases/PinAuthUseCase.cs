using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — PIN + (istəyə bağlı) 2FA giriş axını. Lockout məntiqi burada mərkəzləşdirilib.
/// Real infrastruktur (DB, TOTP) DI ilə injektə edilir.
///
/// <para>
/// <b>Y-04 — TENANT İZOLYASİYASI (bu sinfin ən vacib invariantı):</b> əvvəl HƏR DB oxu/yazısı
/// və HƏR audit yazısı sabit <c>TenantScope.Root</c> ilə gedirdi. Nəticə üç qatlı idi:
/// <list type="bullet">
/// <item>SQL-dəki <c>(@tenantId::uuid IS NULL OR …)</c> filtri sönürdü;</item>
/// <item>bağlantıda <c>app.is_master='true'</c> qoyulurdu — RLS bypass;</item>
/// <item><c>audit_logs.tenant_id</c> NULL düşürdü — iz hansı tenant-a aid olduğu itirdi.</item>
/// </list>
/// Yəni A terminalı BAŞQA tenant-ın işçisinin PIN hash-ini və lockout sayğacını oxuyub yaza
/// bilirdi. İndi scope ÇAĞIRANDAN gəlir və <see cref="TenantScope.Root"/> ilə PIN yoxlaması
/// FAIL-CLOSED rədd edilir: PIN sahibi HƏMİŞƏ konkret bir tenant-ın işçisidir, vendor
/// cross-tenant PIN yoxlaması üçün legitim ssenari yoxdur.
/// </para>
/// </summary>
public sealed class PinAuthUseCase
{
    private readonly IEmployeeCredentialsStore _store;
    private readonly IPinHasher _hasher;
    private readonly ITotpVerifier _totp;
    private readonly PinPolicy _fallbackPolicy;
    private readonly ISystemLimits? _limits;
    private readonly IAmbientTenantContext? _ambientTenant;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;
    // Senior review #6 fix: TOCTOU qorunması — hər employee üçün per-key SemaphoreSlim.
    // İki paralel bad PIN eyni employeeId üçün eyni anda gələrsə, sayğac 1 dəfə deyil,
    // 2 dəfə artacaq (atomic). Multi-instance-də DB constraint / atomic UPDATE tələb olunur,
    // amma proses daxilində bu kifayətdir. Cleanup: 1000+ entry sonra ən köhnəni sıxışdır.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> _perEmpLocks = new();
    private static SemaphoreSlim LockFor(Guid empId) =>
        _perEmpLocks.GetOrAdd(empId, _ => new SemaphoreSlim(1, 1));

    /// <param name="policy">
    /// Fallback siyasət. Y-35-dən sonra REAL dəyər <paramref name="limits"/> vasitəsilə
    /// <c>PIN_MAX_FAILED_ATTEMPTS</c> / <c>PIN_LOCKOUT_MINUTES</c>-dən per-tenant oxunur;
    /// bu parametr yalnız limit portu olmayan (test/erkən-boot) hallar üçündür.
    /// </param>
    /// <param name="limits">Y-35 — Root-un təyin etdiyi PIN limitləri. <c>null</c> → fallback.</param>
    /// <param name="ambientTenant">
    /// Y-04 — köhnə, scope-suz <see cref="AuthenticateAsync(Guid, string, string?, CancellationToken)"/>
    /// overload-u üçün tenant mənbəyi. Yeni çağırışlar scope-u AÇIQ ötürür.
    /// </param>
    public PinAuthUseCase(
        IEmployeeCredentialsStore store,
        IPinHasher hasher,
        ITotpVerifier totp,
        IAuditLog audit,
        IServerClock clock,
        PinPolicy? policy = null,
        ISystemLimits? limits = null,
        IAmbientTenantContext? ambientTenant = null)
    {
        _store = store;
        _hasher = hasher;
        _totp = totp;
        _audit = audit;
        _clock = clock;
        _fallbackPolicy = policy ?? PinPolicy.Default;
        _limits = limits;
        _ambientTenant = ambientTenant;
    }

    /// <summary>
    /// Y-04 — köhnə, tenant scope-suz imza. Scope <see cref="IAmbientTenantContext"/>-dən
    /// bərpa edilir; kontekst yoxdursa əməliyyat FAIL-CLOSED rədd olunur (sükutla
    /// <c>TenantScope.Root</c>-a düşmək məhz düzəltdiyimiz qüsurdur).
    /// </summary>
    [Obsolete("Y-04: tenant scope məcburidir — AuthenticateAsync(TenantScope, ...) overload-una keç")]
    public Task<AuthAttemptResult> AuthenticateAsync(Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken = default)
        => AuthenticateAsync(ResolveAmbientScope(), employeeId, pin, totpCode, cancellationToken);

    private TenantScope ResolveAmbientScope()
    {
        if (_ambientTenant is null)
            throw new InvalidOperationException(
                "PIN yoxlaması tenant konteksti olmadan aparıla bilməz: nə TenantScope ötürülüb, " +
                "nə də IAmbientTenantContext inject edilib (Y-04 fail-closed).");

        var current = _ambientTenant.Current;
        if (current is null)
            throw new InvalidOperationException(
                "PIN yoxlaması üçün aktiv tenant yoxdur: " + _ambientTenant.UnavailableReasonAz);

        return current.Scope;
    }

    public async Task<AuthAttemptResult> AuthenticateAsync(
        TenantScope tenantScope, Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        // Y-04 fail-closed: Root scope RLS-i söndürür və `audit_logs.tenant_id`-ni NULL edir.
        // PIN sahibi həmişə konkret tenant-ın işçisidir — vendor cross-tenant PIN yoxlaması
        // üçün legitim ssenari YOXDUR, ona görə bu hal istisna ilə kəsilir (sükutla keçmir).
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "PIN yoxlaması Root (cross-tenant) scope ilə aparıla bilməz — işçinin öz " +
                "tenant scope-u ötürülməlidir (Y-04, SEC-008 fail-closed).");

        // Per-employee lock TOCTOU-nu proses daxilində atomic edir (senior review #6).
        var gate = LockFor(employeeId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await AuthenticateInternalAsync(tenantScope, employeeId, pin, totpCode, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Y-35 — kilid parametrləri hər cəhddə Root-un cari dəyərindən oxunur.
    /// Limit portu yoxdursa konstruktordakı fallback qalır.
    /// </summary>
    private ValueTask<PinPolicy> ResolvePolicyAsync(TenantScope tenantScope, CancellationToken cancellationToken)
        => _limits is null
            ? new ValueTask<PinPolicy>(_fallbackPolicy)
            : PinPolicy.LoadAsync(_limits, tenantScope, cancellationToken);

    private async Task<AuthAttemptResult> AuthenticateInternalAsync(TenantScope tenantScope, Guid employeeId, string pin, string? totpCode, CancellationToken cancellationToken)
    {
        var policy = await ResolvePolicyAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        // Pepper yüklənməsi ilə yarışı bağlayır. Açılışda preload ARXA FONDA gedir; kiosk
        // istifadəçisi PIN-i ondan tez yaza bilər və `Verify` "yüklənməyib" istisnası atardı.
        // `PreloadAsync` idempotentdir (yüklənibsə ilk sətirdə qayıdır) və ASYNC-dir —
        // sync-over-async bloklama bura qayıtmır (bax auth #1 fix).
        await _hasher.PreloadAsync(cancellationToken).ConfigureAwait(false);

        var creds = await _store.GetAsync(tenantScope, employeeId, cancellationToken).ConfigureAwait(false);
        if (creds is null || creds.IsDeactivated)
        {
            // BUG FIX (auth #2, user enumeration): əvvəl bu yolda `Verify` ÜMUMİYYƏTLƏ
            // çağırılmırdı — cavab ~1ms-də qayıdırdı, mövcud hesabda isə Argon2 ~150ms
            // sürürdü. Hücumçu employeeId siyahısını sadəcə cavab müddətinə baxaraq
            // "mövcud / mövcud deyil" deyə ayıra bilirdi. İndi Argon2PasswordAuthenticator
            // -dakı naxış kimi dummy hash üzərində eyni işi görürük.
            _hasher.VerifyDummy(pin);
            await _audit.WriteAsync("auth.pin.no_user", employeeId, tenantScope, cancellationToken).ConfigureAwait(false);
            return new AuthAttemptResult(AuthOutcome.Deactivated, null, null);
        }

        // Lockout yoxlaması — server vaxtı ilə (IServerClock deterministik test üçün).
        var (now, _) = await _clock.NowAsync(cancellationToken).ConfigureAwait(false);
        var baselineFailed = creds.FailedAttempts;
        if (creds.LockedUntilUtc is DateTimeOffset until)
        {
            if (until > now)
            {
                var remaining = until - now;
                await _audit.WriteAsync("auth.pin.locked", employeeId, tenantScope, cancellationToken).ConfigureAwait(false);
                return new AuthAttemptResult(AuthOutcome.LockedOut, null, remaining);
            }

            // BUG FIX (auth #3, lockout off-by-one): kilid müddəti bitəndə `FailedAttempts`
            // SIFIRLANMIRDI — sətir hələ də 5 saxlayırdı. Nəticədə 15 dəqiqə gözlədikdən
            // sonra BİR səhv cəhd 6-ya qalxıb dərhal yenidən 15 dəqiqəlik kilid yaradırdı
            // (siyasət 5 cəhd deyir, praktikada 1 idi). Kilid bitibsə sayğac sıfırdan başlayır.
            baselineFailed = 0;
        }

        // PIN hash-i olmayan sətir də (yarımçıq onboarding) dummy verify ilə eyni müddəti
        // sərf etməlidir — əks halda "PIN qurulmayıb" halı yenə vaxtla sızır (auth #2).
        bool pinOk;
        if (string.IsNullOrEmpty(creds.PinHash))
        {
            _hasher.VerifyDummy(pin);
            pinOk = false;
        }
        else
        {
            pinOk = _hasher.Verify(pin, creds.PinHash);
        }

        if (!pinOk)
        {
            var newFailed = baselineFailed + 1;
            DateTimeOffset? newLocked = null;
            if (newFailed >= policy.MaxFailedAttempts)
            {
                newLocked = now.AddMinutes(policy.LockoutMinutes);
            }
            await _store.UpdateAttemptsAsync(tenantScope, employeeId, newFailed, newLocked, cancellationToken).ConfigureAwait(false);
            await _audit.WriteAsync("auth.pin.invalid", employeeId, tenantScope, cancellationToken).ConfigureAwait(false);
            return new AuthAttemptResult(AuthOutcome.InvalidCredentials, null, newLocked - now);
        }

        // 2FA (əgər aktivdirsə)
        if (creds.TotpSecret is not null)
        {
            if (string.IsNullOrEmpty(totpCode))
            {
                return new AuthAttemptResult(AuthOutcome.TotpRequired, null, null);
            }
            // BUG FIX (auth #7): employeeId ötürülür ki, verifier istifadə olunmuş
            // (employeeId, timeStep) cütünü qeyd edib replay-i rədd edə bilsin.
            if (!_totp.Verify(employeeId, creds.TotpSecret, totpCode))
            {
                // SEC-05 (senior review #5): TOTP fail lockout counter-i artırmalıdır —
                // əks halda 10⁶ TOTP brute-force sərbəst gedir (PIN düz keçib TOTP fail
                // dəfələrlə cəhd edilə bilir). PIN counter-i ilə eyni store istifadə et.
                var totpFailed = baselineFailed + 1;
                DateTimeOffset? totpLock = null;
                if (totpFailed >= policy.MaxFailedAttempts)
                    totpLock = now.AddMinutes(policy.LockoutMinutes);
                await _store.UpdateAttemptsAsync(tenantScope, employeeId, totpFailed, totpLock, cancellationToken).ConfigureAwait(false);
                await _audit.WriteAsync("auth.totp.invalid", employeeId, tenantScope, cancellationToken).ConfigureAwait(false);
                return new AuthAttemptResult(AuthOutcome.TotpInvalid, null, totpLock - now);
            }
        }

        // Uğur — sayğac sıfırlanır.
        await _store.UpdateAttemptsAsync(tenantScope, employeeId, 0, null, cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync("auth.success", employeeId, tenantScope, cancellationToken).ConfigureAwait(false);
        return new AuthAttemptResult(AuthOutcome.Success, employeeId, null);
    }
}

public sealed record EmployeeCredentials(
    Guid EmployeeId,
    string? PinHash,
    string? TotpSecret,
    int FailedAttempts,
    DateTimeOffset? LockedUntilUtc,
    bool IsDeactivated);

public interface IEmployeeCredentialsStore
{
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə imza [Obsolete] — PIN hash/lockout oxu-yazısı per-tenant
    /// izolyasiya edilməlidir, çünki eyni <c>employee_id</c> müxtəlif tenant-lərdə görünə
    /// bilər (kadr köçürməsi, test data). TenantScope overload-una köçürül.
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu oxu: <c>SELECT ... WHERE id = @id AND (Root OR tenant_id = @tenantId)</c>.
    /// Default impl köhnə metoda düşür — in-memory adapterlər override etməyə məcbur deyil.
    /// </summary>
    Task<EmployeeCredentials?> GetAsync(KompasOS.Core.Domain.Auth.TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetAsync(employeeId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <remarks>Wave 8 B3: TenantScope overload-una keç.</remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task UpdateAttemptsAsync(Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scope-lu yazı: UPDATE WHERE-də tenant filter var — cross-tenant
    /// employee_id kollisyası halında yalnış sətri toxumur.</summary>
    Task UpdateAttemptsAsync(KompasOS.Core.Domain.Auth.TenantScope tenantScope, Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return UpdateAttemptsAsync(employeeId, failedAttempts, lockedUntilUtc, cancellationToken);
#pragma warning restore CS0618
    }
}

public interface ITotpVerifier
{
    /// <remarks>
    /// <b>Replay qorunması YOXDUR</b> — bu overload yalnız kod formatını/pəncərəni yoxlayır.
    /// Login axınlarında <see cref="Verify(Guid, string, string)"/> istifadə edilməlidir.
    /// </remarks>
    bool Verify(string secret, string code);

    /// <summary>
    /// Replay-qoruyucu doğrulama: eyni <c>(employeeId, timeStep)</c> cütü ikinci dəfə qəbul
    /// olunmur. ±1 pəncərə tolerantlığı kodun 90 saniyə ərzində təkrar istifadəsinə imkan
    /// verirdi — çiynin üstündən baxıb kodu görən şəxs eyni kodla ikinci sessiya aça bilirdi.
    /// <para>Default impl köhnə overload-a düşür — in-memory/test verifier-lər override
    /// etməyə məcbur deyil.</para>
    /// </summary>
    bool Verify(Guid employeeId, string secret, string code) => Verify(secret, code);
}

public interface IAuditLog
{
    /// <summary>
    /// <b>Wave 7 tenant isolation:</b> köhnə imza — cərgəyə <c>tenant_id</c> NULL yazır (vendor/cross-tenant
    /// oxu üçün Root sentinel-i ilə eyni). Yeni çağırılar aşağıdakı <see cref="WriteAsync(string, Guid?, TenantScope, CancellationToken)"/>
    /// overload-una köçürülməlidir — audit-critical row-larda tenant izolyasiyası birinci qatdır
    /// (bax <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §1.1).
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §1.1)")]
    Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu audit yazısı. INSERT sətrində <c>tenant_id</c> sütunu doldurulur.
    /// <para>
    /// <b>Root scope davranışı:</b> <see cref="tenantScope"/> keçirsə <c>tenant_id</c> = <c>NULL</c>
    /// yazılır (vendor/master audit izi cross-tenant görünür — bu, "kimsə context set etməyi
    /// unutdu" ilə fərqli semantikadır, çünki Root scope bilərəkdən seçilmiş sentineldir).
    /// </para>
    /// <para>
    /// <b>Default impl:</b> köhnə <see cref="WriteAsync(string, Guid?, CancellationToken)"/>-ə düşür —
    /// test/in-memory adapterləri override etməyə məcbur DEYİL. Real Postgres adapter-i
    /// (<c>SupabaseAuditLog</c>) override edir ki, <c>tenant_id</c> sütunu doldurulsun.
    /// </para>
    /// </summary>
    Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return WriteAsync(action, subjectId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// HƏDƏF və SƏBƏB daşıyan audit yazısı — <c>entity_id</c> və <c>reason</c> sütunları.
    /// <para>
    /// <b>Niyə lazımdır:</b> qısa imza yalnız «kim» və «nə tipli hərəkət» yazır. Rol icazəsi
    /// dəyişəndə jurnalda «position.flag_revoked» görünürdü, amma HANSI rolun HANSI icazəsinin
    /// götürüldüyü heç yerdə yox idi — Satıcıların söhbəti niyə bağlandı sualının cavabı
    /// audit jurnalında tapılmırdı (canlı yoxlama 2026-09-27).
    /// </para>
    /// <para>
    /// <b>Default impl</b> detalları ATIR və qısa imzaya düşür — test/in-memory adapterləri
    /// override etməyə məcbur deyil. Real Postgres adapter-i (<c>SupabaseAuditLog</c>) hər
    /// ikisini yazır.
    /// </para>
    /// </summary>
    Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope,
        Guid? entityId, string? reason, CancellationToken cancellationToken = default)
        => WriteAsync(action, subjectId, tenantScope, cancellationToken);
}
