using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-06 — SEC-011 sessiya müddəti idarəsi.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="IAuthSessionStore"/>-un heç bir implementasiyası yox idi və
/// yeganə <see cref="ISessionManager"/> impl-i RAM-da saxlayan, produksiyada HEÇ VAXT
/// çağırılmayan bir sinif idi. Nəticədə admin paneli sessiyası nə yaradılırdı, nə də
/// müddəti bitirdi — açıq qalmış panel əbədi açıq qalırdı.
/// </para>
///
/// <para>
/// Bu testlər <see cref="PersistentSessionManager"/>-in DAVRANIŞINI kilidləyir: müddət
/// hesablanması, mütləq tavanın uzadıla bilməməsi, fail-closed vaxt qərarları.
/// </para>
/// </summary>
public class PersistentSessionManagerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Employee = Guid.Parse("66666666-7777-8888-9999-000000000000");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static PersistentSessionManager Make(
        InMemoryAuthSessionStore store,
        MovableClock clock,
        ISystemLimits? limits = null,
        IAmbientTenantContext? ambient = null) =>
        new(store, limits ?? new FixedLimits(idleMinutes: 30, adminAbsoluteHours: 8, cameraAbsoluteHours: 12),
            clock, ambient ?? new FixedAmbient(Tenant),
            NullLogger<PersistentSessionManager>.Instance);

    [Fact]
    public async Task Issue_persists_session_and_returns_token_only_once()
    {
        var store = new InMemoryAuthSessionStore();
        var mgr = Make(store, new MovableClock(T0));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);

        Assert.False(string.IsNullOrWhiteSpace(issued.Token));
        Assert.Single(store.Saved);

        // Açıq token BAZAYA düşməməlidir — yalnız hash (SEC-011).
        var persisted = Assert.Single(store.Saved.Values);
        Assert.NotEqual(issued.Token, persisted.TokenHash);
        Assert.Equal(PersistentSessionManager.HashToken(issued.Token), persisted.TokenHash);
    }

    [Fact]
    public async Task Admin_session_uses_limits_from_system_limits_not_constants()
    {
        var store = new InMemoryAuthSessionStore();
        var mgr = Make(store, new MovableClock(T0),
            new FixedLimits(idleMinutes: 5, adminAbsoluteHours: 2, cameraAbsoluteHours: 12));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);

        Assert.Equal(TimeSpan.FromMinutes(5), issued.IdleTimeout);
        Assert.Equal(T0.AddHours(2), issued.AbsoluteExpiryUtc);
    }

    /// <summary>Kamera panelində hərəkətsizlik pəncərəsi QƏSDƏN yoxdur (SEC-011).</summary>
    [Fact]
    public async Task Camera_dashboard_has_no_idle_window()
    {
        var store = new InMemoryAuthSessionStore();
        var mgr = Make(store, new MovableClock(T0));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.CameraDashboard);

        Assert.Equal(TimeSpan.Zero, issued.IdleTimeout);
        Assert.Equal(T0.AddHours(12), issued.AbsoluteExpiryUtc);
    }

    [Fact]
    public async Task Validate_returns_null_after_idle_window_passes()
    {
        var store = new InMemoryAuthSessionStore();
        var clock = new MovableClock(T0);
        var mgr = Make(store, clock, new FixedLimits(idleMinutes: 30, adminAbsoluteHours: 8, cameraAbsoluteHours: 12));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);
        Assert.NotNull(await mgr.ValidateAsync(issued.Token));

        clock.Now = T0.AddMinutes(31);
        Assert.Null(await mgr.ValidateAsync(issued.Token));
    }

    /// <summary>
    /// ƏSAS SEC-011 İNVARİANTI: hərəkətsizlik pəncərəsi uzana bilər, MÜTLƏQ tavan ƏSLA.
    /// </summary>
    [Fact]
    public async Task Touch_never_extends_beyond_absolute_ceiling()
    {
        var store = new InMemoryAuthSessionStore();
        var clock = new MovableClock(T0);
        var mgr = Make(store, clock, new FixedLimits(idleMinutes: 30, adminAbsoluteHours: 1, cameraAbsoluteHours: 12));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);

        // 50 dəqiqədə bir «hələ buradayam» — mütləq tavan 1 saatdır.
        clock.Now = T0.AddMinutes(50);
        await mgr.TouchAsync(issued.Token);

        var persisted = Assert.Single(store.Saved.Values);
        Assert.True(persisted.ExpiresAt <= persisted.AbsoluteExpiry,
            $"ExpiresAt={persisted.ExpiresAt} AbsoluteExpiry={persisted.AbsoluteExpiry}");
        Assert.Equal(T0.AddHours(1), persisted.AbsoluteExpiry);

        // Tavandan sonra sessiya nə qədər «touch» edilsə də etibarsızdır.
        clock.Now = T0.AddMinutes(61);
        Assert.Null(await mgr.ValidateAsync(issued.Token));
    }

    [Fact]
    public async Task Touch_on_expired_session_does_not_resurrect_it()
    {
        var store = new InMemoryAuthSessionStore();
        var clock = new MovableClock(T0);
        var mgr = Make(store, clock, new FixedLimits(idleMinutes: 10, adminAbsoluteHours: 8, cameraAbsoluteHours: 12));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);

        clock.Now = T0.AddMinutes(15);       // idle pəncərəsi keçdi
        await mgr.TouchAsync(issued.Token);  // arxa fon ping-i

        Assert.Null(await mgr.ValidateAsync(issued.Token));
    }

    [Fact]
    public async Task Revoke_invalidates_session_and_is_idempotent()
    {
        var store = new InMemoryAuthSessionStore();
        var mgr = Make(store, new MovableClock(T0));

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);
        await mgr.RevokeAsync(issued.Token, "USER_LOGOUT");
        await mgr.RevokeAsync(issued.Token, "USER_LOGOUT");   // təkrar — sınmamalıdır

        Assert.Null(await mgr.ValidateAsync(issued.Token));
        Assert.True(Assert.Single(store.Saved.Values).IsRevoked);
    }

    /// <summary>
    /// Vaxt etibarsızdırsa sessiya YARADILMIR — mütləq tavan etibarsız andan hesablansaydı
    /// sessiya nəzərdə tutulandan qat-qat uzun yaşaya bilərdi.
    /// </summary>
    [Fact]
    public async Task Issue_is_rejected_when_server_clock_is_untrusted()
    {
        var store = new InMemoryAuthSessionStore();
        var clock = new MovableClock(T0) { Trust = TimeTrustLevel.Untrusted };
        var mgr = Make(store, clock);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel));
        Assert.Empty(store.Saved);
    }

    /// <summary>
    /// Validasiyada etibarsız vaxt = sessiya ETİBARSIZ (fail-closed). Müddətin keçmədiyini
    /// sübut edə bilmiriksə, keçib saymalıyıq — əks halda lokal saatı geri çevirmək
    /// sessiyanı əbədiləşdirərdi.
    /// </summary>
    [Fact]
    public async Task Validate_fails_closed_when_clock_becomes_untrusted()
    {
        var store = new InMemoryAuthSessionStore();
        var clock = new MovableClock(T0);
        var mgr = Make(store, clock);

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);
        Assert.NotNull(await mgr.ValidateAsync(issued.Token));

        clock.Trust = TimeTrustLevel.Untrusted;
        Assert.Null(await mgr.ValidateAsync(issued.Token));
    }

    /// <summary>
    /// Tenant kontekstsiz sessiya AXTARILMIR — «tenant bilinmir, hər yerdə axtaraq»
    /// RLS filtrini mənasız edərdi.
    /// </summary>
    [Fact]
    public async Task Validate_fails_closed_without_tenant_context()
    {
        var store = new InMemoryAuthSessionStore();
        var clock = new MovableClock(T0);
        var ambient = new FixedAmbient(Tenant);
        var mgr = Make(store, clock, ambient: ambient);

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);
        ambient.TenantId = null;

        Assert.Null(await mgr.ValidateAsync(issued.Token));
    }

    /// <summary>
    /// Limit mənbəyi çökəndə ƏN QISA təhlükəsiz dəyər tətbiq olunur — «oxunmadı, deməli
    /// limitsiz» qərarı SEC-011-i ləğv edərdi.
    /// </summary>
    [Fact]
    public async Task Unreadable_limits_fall_back_to_short_safe_values()
    {
        var store = new InMemoryAuthSessionStore();
        var mgr = Make(store, new MovableClock(T0), new ThrowingLimits());

        var issued = await mgr.IssueAsync(Tenant, Employee, SessionProfile.AdminPanel);

        Assert.Equal(PersistentSessionManager.FallbackAdminIdle, issued.IdleTimeout);
        Assert.Equal(T0 + PersistentSessionManager.FallbackAdminAbsolute, issued.AbsoluteExpiryUtc);
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    private sealed class InMemoryAuthSessionStore : IAuthSessionStore
    {
        public Dictionary<Guid, AuthSession> Saved { get; } = new();

        public Task<AuthSession?> GetByTokenHashAsync(Guid tenantId, string tokenHash, CancellationToken ct = default)
        {
            foreach (var s in Saved.Values)
                if (s.TokenHash == tokenHash && s.TenantId == tenantId)
                    return Task.FromResult<AuthSession?>(s);
            return Task.FromResult<AuthSession?>(null);
        }

        public Task<AuthSession?> GetByIdAsync(Guid tenantId, Guid sessionId, CancellationToken ct = default)
            => Task.FromResult(Saved.TryGetValue(sessionId, out var s) && s.TenantId == tenantId ? s : null);

        public Task SaveAsync(AuthSession session, CancellationToken ct = default)
        {
            Saved[session.Id] = session;
            return Task.CompletedTask;
        }
    }

    private sealed class MovableClock : IServerClock
    {
        public MovableClock(DateTimeOffset now) => Now = now;
        public DateTimeOffset Now { get; set; }
        public TimeTrustLevel Trust { get; set; } = TimeTrustLevel.ServerVerified;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((Now, Trust));
    }

    private sealed class FixedAmbient : IAmbientTenantContext
    {
        public FixedAmbient(Guid? tenantId) => TenantId = tenantId;
        public Guid? TenantId { get; set; }
        public AmbientTenant? Current =>
            TenantId is Guid id ? new AmbientTenant(TenantScope.Create(id), id) : null;
        public string UnavailableReasonAz => "Aktiv şirkət yoxdur (test).";
    }

    private sealed class FixedLimits : ISystemLimits
    {
        private readonly int _idleMinutes;
        private readonly int _adminAbsoluteHours;
        private readonly int _cameraAbsoluteHours;

        public FixedLimits(int idleMinutes, int adminAbsoluteHours, int cameraAbsoluteHours)
        {
            _idleMinutes = idleMinutes;
            _adminAbsoluteHours = adminAbsoluteHours;
            _cameraAbsoluteHours = cameraAbsoluteHours;
        }

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(DefaultLimits.Get(key) ?? string.Empty);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(Resolve(key));
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult((decimal)Resolve(key));
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(false);

        private int Resolve(SystemLimitKey key) => key switch
        {
            SystemLimitKey.AdminPanelSessionIdleTimeoutMinutes => _idleMinutes,
            SystemLimitKey.AdminPanelSessionAbsoluteTimeoutHours => _adminAbsoluteHours,
            SystemLimitKey.CameraDashboardSessionAbsoluteTimeoutHours => _cameraAbsoluteHours,
            _ => 0,
        };
    }

    private sealed class ThrowingLimits : ISystemLimits
    {
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("limit mənbəyi əlçatmazdır");
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("limit mənbəyi əlçatmazdır");
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("limit mənbəyi əlçatmazdır");
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("limit mənbəyi əlçatmazdır");
    }
}
