using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-35 (qalıq) — <c>KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS</c> / <c>KIOSK_STORE_PIN_LOCKOUT_MINUTES</c>.
///
/// <para>
/// <b>NƏ SINMIŞDI:</b> <see cref="InMemoryPinThrottle"/> üç dəyəri də hardcode edirdi —
/// 5 cəhd, 2 dəqiqəlik pəncərə, 15 dəqiqəlik kilid. Hər ikisi canlı bazada mövcud idi və
/// Root panelində dəyişdirilə bilirdi; heç nə baş vermirdi. Nəticədə işçi PIN ekranı
/// (<c>PIN_*</c> açarları) konfiqurasiya olunurdu, terminal throttle-ı isə yox — Root
/// eyni ekranda iki fərqli davranış görürdü.
/// </para>
/// </summary>
public class KioskPinThrottleLimitTests
{
    private static readonly Guid Tenant = new("aaaa1111-0000-0000-0000-00000000cafe");
    private const string Machine = "machine-hash-1";

    private static InMemoryPinThrottle Build(ISystemLimits? limits) =>
        new(NullLogger<InMemoryPinThrottle>.Instance, limits);

    // ─────────────────── siyasət obyektinin özü ─────────────────── //

    /// <summary>
    /// SPEC defoltu 20/15-dir. Köhnə hardcode 5 idi — bu, SPEC-də qarşılığı olmayan dəyər idi.
    /// Sayğac TERMİNAL-səviyyəlidir: bir işçinin PIN-i unutması bütün mağazanı bloklamamalıdır.
    /// </summary>
    [Fact]
    public void The_spec_default_is_twenty_attempts_and_fifteen_minutes()
    {
        Assert.Equal(20, KioskPinThrottlePolicy.Default.MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), KioskPinThrottlePolicy.Default.WindowAndLockout);
    }

    /// <summary>Qüsurlu Root sətri kiosk girişini bloklamır — SPEC hədlərinə sıxılır.</summary>
    [Theory]
    [InlineData(0, 0, 20, 15)]        // yazılmayıb → defolt
    [InlineData(-7, -3, 20, 15)]      // mənfi → defolt
    [InlineData(1, 0, 5, 15)]         // min_value 5-dən aşağı → 5
    [InlineData(999, 999, 50, 60)]    // max_value-dan yuxarı → 50 / 60
    [InlineData(30, 45, 30, 45)]      // diapazon daxilində — toxunulmur
    public void Malformed_limits_are_clamped_to_the_spec_range(
        int rawAttempts, int rawMinutes, int expectedAttempts, int expectedMinutes)
    {
        var p = KioskPinThrottlePolicy.From(rawAttempts, rawMinutes);
        Assert.Equal(expectedAttempts, p.MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), p.WindowAndLockout);
    }

    /// <summary>Tenant məlum deyilsə (Guid.Empty / Root sentinel) qapı AÇILMIR — defolta düşür.</summary>
    [Fact]
    public async Task An_unknown_tenant_falls_back_to_the_default_never_to_no_limit()
    {
        var limits = new FakeLimits(maxAttempts: 7, lockoutMinutes: 40);
        Assert.Equal(KioskPinThrottlePolicy.Default,
            await KioskPinThrottlePolicy.LoadAsync(limits, TenantScope.TryCreate(Guid.Empty)));
        Assert.Equal(KioskPinThrottlePolicy.Default,
            await KioskPinThrottlePolicy.LoadAsync(null, TenantScope.TryCreate(Tenant)));
    }

    [Fact]
    public void TryCreate_rejects_the_placeholder_and_the_root_sentinel()
    {
        Assert.Null(TenantScope.TryCreate(Guid.Empty));
        Assert.Null(TenantScope.TryCreate(TenantScope.Root.TenantId));
        Assert.NotNull(TenantScope.TryCreate(Tenant));
    }

    // ─────────────────── throttle-ın özü ─────────────────── //

    /// <summary>
    /// <b>Y-35 (qalıq) mərkəzi qaydası.</b> Root 8 cəhd təyin edir → terminal 8-də kilidlənir,
    /// köhnə hardcode 5-də yox.
    /// <para>Sabotaj: <c>RegisterAttemptAsync</c>-dəki <c>policy</c> oxusunu sabit dəyərlə əvəz et.</para>
    /// </summary>
    [Fact]
    public async Task The_lock_threshold_comes_from_the_root_configured_limit()
    {
        var limits = new FakeLimits(maxAttempts: 8, lockoutMinutes: 40);
        var throttle = Build(limits);

        for (var i = 1; i <= 7; i++)
        {
            await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);
            var mid = await throttle.CheckAsync(Tenant, Machine);
            Assert.False(mid.IsLocked, $"{i}-ci cəhddən sonra kilidlənməməli idi (hədd 8).");
        }

        await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);
        var locked = await throttle.CheckAsync(Tenant, Machine);

        Assert.True(locked.IsLocked);
        Assert.Equal(8, locked.FailedAttemptsInWindow);
    }

    /// <summary>Kilid müddəti də Root-dandır: 40 dəqiqə, defolt 15 deyil.</summary>
    [Fact]
    public async Task The_lock_duration_comes_from_the_root_configured_limit()
    {
        var limits = new FakeLimits(maxAttempts: 5, lockoutMinutes: 40);
        var throttle = Build(limits);

        for (var i = 0; i < 5; i++)
            await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);

        var state = await throttle.CheckAsync(Tenant, Machine);

        Assert.True(state.IsLocked);
        var remaining = state.LockedUntilUtc!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(remaining.TotalMinutes, 39, 40.1);
    }

    /// <summary>
    /// Limit portu yoxdursa SPEC defoltu işləyir (20) — köhnə 5 DEYİL. Bu, davranış
    /// dəyişikliyini AÇIQ kilidləyir ki, sükutla geri sürüşməsin.
    /// </summary>
    [Fact]
    public async Task Without_a_limits_port_the_spec_default_of_twenty_applies()
    {
        var throttle = Build(null);

        for (var i = 0; i < 19; i++)
            await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);
        Assert.False((await throttle.CheckAsync(Tenant, Machine)).IsLocked);

        await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);
        Assert.True((await throttle.CheckAsync(Tenant, Machine)).IsLocked);
    }

    /// <summary>
    /// <b>Parol qapısı QƏSDƏN AYRIDIR.</b> Root «kiosk PIN» adlı parametri 50-yə qaldırsa,
    /// admin PAROL qapısı 5-də qalmalıdır — əks halda istifadəçinin gözləyə bilməyəcəyi
    /// gizli zəifləmə olardı.
    /// <para>Sabotaj: <c>ResolvePolicyAsync</c>-dəki <c>PasswordLogin</c> qolunu sil.</para>
    /// </summary>
    [Fact]
    public async Task Password_login_does_not_inherit_the_kiosk_pin_limits()
    {
        var limits = new FakeLimits(maxAttempts: 50, lockoutMinutes: 60);
        var throttle = Build(limits);

        for (var i = 0; i < 5; i++)
            await throttle.RegisterAttemptAsync(
                Tenant, "pwd:root", success: false, PinThrottleKind.PasswordLogin);

        var state = await throttle.CheckAsync(Tenant, "pwd:root", PinThrottleKind.PasswordLogin);

        Assert.True(state.IsLocked, "Parol yolu 5 cəhddə kilidlənməlidir — kiosk həddini miras almamalıdır.");
        Assert.Equal(0, limits.KioskKeyReads);
    }

    /// <summary>Limitlər per-tenant-dır — oxu tenant scope-u ilə getməlidir.</summary>
    [Fact]
    public async Task Limits_are_read_per_tenant()
    {
        var limits = new FakeLimits(maxAttempts: 8, lockoutMinutes: 40);
        var throttle = Build(limits);

        await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);

        Assert.Contains(SystemLimitKey.KioskStorePinMaxFailedAttempts, limits.SeenKeys);
        Assert.Contains(SystemLimitKey.KioskStorePinLockoutMinutes, limits.SeenKeys);
        Assert.All(limits.SeenScopes, s => Assert.Equal(Tenant, s.TenantId));
    }

    /// <summary>Uğurlu cəhd sayğacı sıfırlamır (SEC-01 dövrə 3) — düzəliş bunu pozmamalıdır.</summary>
    [Fact]
    public async Task Success_still_does_not_reset_the_counter()
    {
        var throttle = Build(new FakeLimits(maxAttempts: 5, lockoutMinutes: 15));

        await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);
        await throttle.RegisterAttemptAsync(Tenant, Machine, success: false);
        await throttle.RegisterAttemptAsync(Tenant, Machine, success: true);

        Assert.Equal(2, (await throttle.CheckAsync(Tenant, Machine)).FailedAttemptsInWindow);
    }

    /// <summary>K-21 görünürlük siyahısı.</summary>
    [Theory]
    [InlineData(SystemLimitKey.KioskStorePinMaxFailedAttempts)]
    [InlineData(SystemLimitKey.KioskStorePinLockoutMinutes)]
    public void The_kiosk_pin_keys_are_marked_as_wired(SystemLimitKey key)
        => Assert.True(SystemLimitUsage.IsWired(key));

    // ─────────────────── dublyor ─────────────────── //

    private sealed class FakeLimits : ISystemLimits
    {
        private readonly int _maxAttempts;
        private readonly int _lockoutMinutes;
        public readonly List<SystemLimitKey> SeenKeys = new();
        public readonly List<TenantScope> SeenScopes = new();

        public int KioskKeyReads => SeenKeys.FindAll(k =>
            k is SystemLimitKey.KioskStorePinMaxFailedAttempts
              or SystemLimitKey.KioskStorePinLockoutMinutes).Count;

        public FakeLimits(int maxAttempts, int lockoutMinutes)
        {
            _maxAttempts = maxAttempts;
            _lockoutMinutes = lockoutMinutes;
        }

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        public ValueTask<int> GetIntAsync(TenantScope scope, SystemLimitKey key, CancellationToken ct = default)
        {
            SeenKeys.Add(key);
            SeenScopes.Add(scope);
            return new ValueTask<int>(key switch
            {
                SystemLimitKey.KioskStorePinMaxFailedAttempts => _maxAttempts,
                SystemLimitKey.KioskStorePinLockoutMinutes => _lockoutMinutes,
                _ => 0,
            });
        }
    }
}
