using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SEC-01: kiosk terminal PIN throttle-un RAM impl-i. Rolling window daxilində N ardıcıl
/// fail → eyni müddətdə lockout.
///
/// <para>
/// <b>Y-35 (qalıq) — ÜÇ DƏYƏR DƏ HARDCODE İDİ:</b> 5 cəhd, 2 dəqiqəlik pəncərə,
/// 15 dəqiqəlik kilid. <c>KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS</c> və
/// <c>KIOSK_STORE_PIN_LOCKOUT_MINUTES</c> canlı bazada vardı, Root panelində görünürdü və
/// HEÇ BİR KOD onları oxumurdu. İndi hər çağırışda per-tenant oxunur
/// (<see cref="KioskPinThrottlePolicy"/>); ayrıca 2 dəqiqəlik pəncərə anlayışı SİLİNDİ —
/// SPEC-də pəncərə ilə kilid EYNİ açardır.
/// </para>
///
/// <para>
/// <b>Parol yolu QƏSDƏN AYRIDIR:</b> <see cref="PinThrottleKind.PasswordLogin"/> Root
/// parametrinə bağlanmır və sabit sərt hədd saxlayır. Səbəb
/// <see cref="PinThrottleKind"/> sənədindədir: «kiosk PIN» adlı parametr admin parol
/// qapısını sükutla dəyişməməlidir.
/// </para>
///
/// <para>
/// <b>Sabit pəncərə (DB-də deyil):</b> RAM store terminal-per-terminaldır — production-da bir
/// terminalın throttle-i başqa terminala transfer olunmur (Python-da Postgres
/// <c>pin_throttle</c> cədvəli bunu paylaşır). Bu impl proses təzələnəndə sıfırlanır —
/// Postgres impl (növbəti mərhələ) bunu davam etdirəcək.
/// </para>
/// </summary>
public sealed class InMemoryPinThrottle : IPinThrottle
{
    private readonly ILogger<InMemoryPinThrottle> _log;
    private readonly ISystemLimits? _limits;

    /// <summary>
    /// Parol login-i üçün sabit siyasət — Root açarına BAĞLANMIR (bax
    /// <see cref="PinThrottleKind.PasswordLogin"/>). Dəyərlər Y-35-dən əvvəlki parol
    /// davranışını qoruyur: 5 cəhd, sonra 15 dəqiqə kilid.
    /// </summary>
    private static readonly KioskPinThrottlePolicy PasswordPolicy =
        new(MaxFailedAttempts: 5, WindowAndLockout: TimeSpan.FromMinutes(15));

    private sealed class State
    {
        public int FailedCount;
        public DateTimeOffset WindowStart;
        public DateTimeOffset? LockedUntil;
    }

    private readonly ConcurrentDictionary<string, State> _byKey = new();

    /// <param name="limits">
    /// Y-35 — <c>KIOSK_STORE_PIN_*</c> parametrləri. <c>null</c> olarsa
    /// <see cref="KioskPinThrottlePolicy.Default"/> tətbiq olunur (20 cəhd / 15 dəqiqə).
    /// </param>
    public InMemoryPinThrottle(ILogger<InMemoryPinThrottle> log, ISystemLimits? limits = null)
    {
        _log = log;
        _limits = limits;
    }

    private static string Key(Guid tenantId, string machineHash) => $"{tenantId}:{machineHash}";

    /// <summary>
    /// Siyasəti həll edir. Limit oxusu ASYNC-dir və <c>lock</c> daxilində edilə bilməz —
    /// ona görə kilidə GİRMƏZDƏN ƏVVƏL oxunur. Bu, layihənin bilinən həssas sahəsidir
    /// (CLAUDE.md concurrency xəbərdarlığı): kilid altında heç bir I/O yoxdur.
    /// </summary>
    private ValueTask<KioskPinThrottlePolicy> ResolvePolicyAsync(
        Guid tenantId, PinThrottleKind kind, CancellationToken cancellationToken)
    {
        if (kind == PinThrottleKind.PasswordLogin)
            return new ValueTask<KioskPinThrottlePolicy>(PasswordPolicy);

        // Xam Guid → scope. Yararsız ID (Guid.Empty / Root sentinel) konfiqurasiya oxusunu
        // dayandırmır, sadəcə defolta düşür — throttle qapısı AÇIQ qalmır.
        return KioskPinThrottlePolicy.LoadAsync(_limits, TenantScope.TryCreate(tenantId), cancellationToken);
    }

    public Task<PinThrottleState> CheckAsync(Guid tenantId, string machineHash, CancellationToken cancellationToken = default)
        => CheckAsync(tenantId, machineHash, PinThrottleKind.KioskTerminalPin, cancellationToken);

    /// <remarks>
    /// Siyasət BURADA oxunmur: <c>CheckAsync</c> yalnız mövcud vəziyyəti oxuyur və
    /// <c>LockedUntil</c> artıq kilid ANINDA hesablanmış dəyərdir. Root müddəti sonradan
    /// azaltsa, davam edən kilid öz vaxtını yaşayır — DB trigger-i də eyni semantikadadır
    /// (<c>locked_until</c> yazı anında sabitlənir). Beləliklə hər PIN ekranı açılışında
    /// artıq bir limit sorğusu getmir.
    /// </remarks>
    public Task<PinThrottleState> CheckAsync(
        Guid tenantId, string machineHash, PinThrottleKind kind, CancellationToken cancellationToken = default)
    {
        var s = _byKey.GetOrAdd(Key(tenantId, machineHash), _ => new State { WindowStart = DateTimeOffset.UtcNow });

        lock (s)
        {
            // Senior review #10 fix: `now` oxusu lock daxilində — əvvəllər kənarda idi
            // və sabit pəncərə hesablaması üçün "check-time" ilə "update-time" fərqli
            // ola bilirdi (concurrent CheckAsync-lər). Lock daxilində atomic olur.
            var now = DateTimeOffset.UtcNow;
            if (s.LockedUntil is { } until && now < until)
                return Task.FromResult(new PinThrottleState(true, s.FailedCount, until));
            if (s.LockedUntil is not null && now >= s.LockedUntil)
            {
                s.LockedUntil = null;
                s.FailedCount = 0;
                s.WindowStart = now;
            }
            return Task.FromResult(new PinThrottleState(false, s.FailedCount, null));
        }
    }

    public Task RegisterAttemptAsync(Guid tenantId, string machineHash, bool success, CancellationToken cancellationToken = default)
        => RegisterAttemptAsync(tenantId, machineHash, success, PinThrottleKind.KioskTerminalPin, cancellationToken);

    public async Task RegisterAttemptAsync(
        Guid tenantId, string machineHash, bool success, PinThrottleKind kind,
        CancellationToken cancellationToken = default)
    {
        var policy = await ResolvePolicyAsync(tenantId, kind, cancellationToken).ConfigureAwait(false);

        var key = Key(tenantId, machineHash);
        var s = _byKey.GetOrAdd(key, _ => new State { WindowStart = DateTimeOffset.UtcNow });
        var now = DateTimeOffset.UtcNow;

        lock (s)
        {
            // Uğur halında sayğac SIFIRLANMIR (SEC-01 dövrə 3). Sabit pəncərə təbii decay verir.
            if (success)
            {
                _log.LogDebug("PIN_ATTEMPT_OK key={Key}", key);
                return;
            }

            // Pəncərə keçmişdirsə sayğacı sıfırla. Pəncərənin uzunluğu kilid müddəti ilə
            // EYNİ açardan gəlir (SPEC: «pəncərə + kilid müddəti»).
            if (now - s.WindowStart > policy.WindowAndLockout)
            {
                s.WindowStart = now;
                s.FailedCount = 0;
            }
            s.FailedCount++;

            if (s.FailedCount >= policy.MaxFailedAttempts)
            {
                s.LockedUntil = now + policy.WindowAndLockout;
                _log.LogWarning(
                    "PIN_TERMINAL_LOCKED key={Key} kind={Kind} after={Fails} until={Until}",
                    key, kind, s.FailedCount, s.LockedUntil);
            }
        }
    }
}
