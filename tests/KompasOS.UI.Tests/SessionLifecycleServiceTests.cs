using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-06 — sessiya müddətinin İSTİFADƏÇİYƏ TOXUNAN tərəfi.
///
/// <para>
/// <b>Nə sınmışdı:</b> admin panelində nə hərəkətsizlik, nə mütləq tavan tətbiq olunurdu —
/// bir dəfə açılmış panel əbədi açıq qalırdı. <c>ADMIN_PANEL_SESSION_*</c> Root
/// parametrləri ölü idi.
/// </para>
///
/// <para>
/// <b>Niyə müddət MONOTON sayğacla ölçülür (test buna görə <c>Func&lt;long&gt;</c> ötürür):</b>
/// sistem saatına bağlı olsaydı, «saatı geri sal» ilə sessiya sonsuz uzadıla bilərdi.
/// Testlər sayğacı irəli sürməklə saatlarla müddəti millisaniyələrdə yoxlayır.
/// </para>
/// </summary>
public class SessionLifecycleServiceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Employee = Guid.NewGuid();

    private sealed class Fixture : IDisposable
    {
        public long NowMs;
        public FakeSessionManager Sessions { get; } = new();
        public SessionLifecycleService Service { get; }
        public List<SessionEndedEventArgs> Ended { get; } = new();

        public Fixture(TimeSpan idle, TimeSpan absolute)
        {
            Sessions.Idle = idle;
            Sessions.Absolute = absolute;
            Service = new SessionLifecycleService(
                Sessions, NullLogger<SessionLifecycleService>.Instance, () => Volatile.Read(ref NowMs));
            Service.SessionEnded += (_, e) => Ended.Add(e);
        }

        public void Advance(TimeSpan by) => Interlocked.Add(ref NowMs, (long)by.TotalMilliseconds);

        public void Dispose() => Service.Dispose();
    }

    [Fact]
    public async Task Start_issues_a_session_and_marks_it_active()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));

        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        Assert.True(f.Service.HasActiveSession);
        Assert.Equal(1, f.Sessions.IssueCount);
    }

    [Fact]
    public async Task Idle_timeout_ends_the_session_with_a_reason()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Advance(TimeSpan.FromMinutes(31));
        await f.Service.TickAsync();

        var ended = Assert.Single(f.Ended);
        Assert.Equal(SessionEndReason.IdleTimeout, ended.Reason);
        Assert.False(f.Service.HasActiveSession);
        Assert.False(string.IsNullOrWhiteSpace(ended.MessageAz));
    }

    /// <summary>Aktivlik hərəkətsizlik sayğacını sıfırlayır — işləyən istifadəçi çıxarılmır.</summary>
    [Fact]
    public async Task Activity_resets_the_idle_window()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        for (var i = 0; i < 5; i++)
        {
            f.Advance(TimeSpan.FromMinutes(20));
            f.Service.NotifyActivity();
            await f.Service.TickAsync();
        }

        Assert.Empty(f.Ended);
        Assert.True(f.Service.HasActiveSession);
    }

    /// <summary>
    /// ƏSAS SEC-011 İNVARİANTI: fasiləsiz aktivlik belə MÜTLƏQ tavanı keçə bilmir.
    /// </summary>
    [Fact]
    public async Task Absolute_ceiling_ends_the_session_even_with_constant_activity()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(2));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        for (var i = 0; i < 20; i++)     // 20 × 10 dəq = 3 saat 20 dəq fasiləsiz iş
        {
            f.Advance(TimeSpan.FromMinutes(10));
            f.Service.NotifyActivity();
            await f.Service.TickAsync();
        }

        var ended = Assert.Single(f.Ended);
        Assert.Equal(SessionEndReason.AbsoluteTimeout, ended.Reason);
    }

    /// <summary>Kamera panelində idle yoxdur — operator ekrana baxır, klikləmir.</summary>
    [Fact]
    public async Task Camera_profile_is_not_ended_by_inactivity()
    {
        using var f = new Fixture(TimeSpan.Zero, TimeSpan.FromHours(12));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.CameraDashboard);

        f.Advance(TimeSpan.FromHours(6));
        await f.Service.TickAsync();

        Assert.Empty(f.Ended);
        Assert.True(f.Service.HasActiveSession);
    }

    /// <summary>
    /// Keçici şəbəkə kəsintisi istifadəçini ÇIXARMIR — bir uğursuz yoxlama kifayət deyil.
    /// Əks halda hər qısa kəsinti bütün terminalları login ekranına atardı.
    /// </summary>
    [Fact]
    public async Task Single_failed_validation_does_not_sign_the_user_out()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ValidationReturnsNull = true;
        await f.Service.TickAsync();

        Assert.Empty(f.Ended);
        Assert.True(f.Service.HasActiveSession);
    }

    /// <summary>Uzaqdan ləğv ARDICIL uğursuzluqlardan sonra tətbiq olunur.</summary>
    [Fact]
    public async Task Repeated_failed_validation_signs_the_user_out()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ValidationReturnsNull = true;
        for (var i = 0; i < SessionLifecycleService.ConsecutiveFailuresBeforeSignOut; i++)
            await f.Service.TickAsync();

        var ended = Assert.Single(f.Ended);
        Assert.Equal(SessionEndReason.RevokedRemotely, ended.Reason);
    }

    /// <summary>Arada uğurlu yoxlama sayğacı sıfırlayır — «2 uğursuz, 1 uğurlu, 2 uğursuz» çıxarmır.</summary>
    [Fact]
    public async Task Successful_validation_resets_the_failure_counter()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ValidationReturnsNull = true;
        await f.Service.TickAsync();
        await f.Service.TickAsync();

        f.Sessions.ValidationReturnsNull = false;
        await f.Service.TickAsync();

        f.Sessions.ValidationReturnsNull = true;
        await f.Service.TickAsync();
        await f.Service.TickAsync();

        Assert.Empty(f.Ended);
    }

    [Fact]
    public async Task End_revokes_the_session_on_the_server()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        await f.Service.EndAsync(SessionEndReason.UserSignOut);

        Assert.Equal(1, f.Sessions.RevokeCount);
        Assert.False(f.Service.HasActiveSession);
    }

    /// <summary>
    /// Serverdə ləğv sınsa belə YERLİ çıxış baş verir — şəbəkə xətası istifadəçini
    /// proqramın içində saxlamaq üçün səbəb deyil.
    /// </summary>
    [Fact]
    public async Task End_completes_locally_even_if_revoke_throws()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.RevokeThrows = true;
        await f.Service.EndAsync(SessionEndReason.UserSignOut);   // istisna sızmamalıdır

        Assert.False(f.Service.HasActiveSession);
    }

    /// <summary>Sessiya bitdikdən sonrakı addımlar heç nə etməməlidir (təkrar hadisə YOX).</summary>
    [Fact]
    public async Task Ticks_after_the_session_ended_are_no_ops()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(10), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Advance(TimeSpan.FromMinutes(11));
        await f.Service.TickAsync();
        await f.Service.TickAsync();
        await f.Service.TickAsync();

        Assert.Single(f.Ended);
    }

    // ─────────── «Sessiyanı dayandır» — qəti cavab gözləmədən (2026-09-26) ─────────── //

    /// <summary>
    /// Baza sətrin LƏĞV olunduğunu deyirsə çıxış İLK yoxlamada olur. Əvvəl bu cavab şəbəkə
    /// xətası ilə eyni sayılırdı və 3 ardıcıl yoxlama (≈3–4 dəq) gözlənilirdi — jurnalda
    /// <c>revoked=true … attempt=1/3</c> görünür, istifadəçi isə içəridə qalırdı.
    /// </summary>
    [Fact]
    public async Task A_revoked_session_ends_on_the_first_check()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ForcedCheck = SessionCheck.Revoked;
        await f.Service.TickAsync();

        var ended = Assert.Single(f.Ended);
        Assert.Equal(SessionEndReason.RevokedRemotely, ended.Reason);
        Assert.False(f.Service.HasActiveSession);
    }

    [Fact]
    public async Task A_server_side_expiry_ends_on_the_first_check()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ForcedCheck = SessionCheck.Expired;
        await f.Service.TickAsync();

        Assert.Single(f.Ended);
    }

    /// <summary>«Yoxlaya bilmədim» isə HƏLƏ də qəti deyil — keçici kəsinti heç kimi çıxarmır.</summary>
    [Fact]
    public async Task An_unknown_answer_still_needs_consecutive_failures()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ForcedCheck = SessionCheck.Unknown;
        await f.Service.TickAsync();
        await f.Service.TickAsync();
        Assert.Empty(f.Ended);

        await f.Service.TickAsync();
        Assert.Single(f.Ended);
    }

    /// <summary>
    /// Öz sessiyasını dayandıran operator taymeri gözləmir: <c>CheckNowAsync</c> yoxlamanı
    /// DƏRHAL aparır.
    /// </summary>
    [Fact]
    public async Task Check_now_ends_a_revoked_session_without_waiting_for_the_timer()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);

        f.Sessions.ForcedCheck = SessionCheck.Revoked;
        await f.Service.CheckNowAsync();

        Assert.Single(f.Ended);
    }

    [Fact]
    public async Task The_current_session_id_is_known_while_signed_in_only()
    {
        using var f = new Fixture(TimeSpan.FromMinutes(30), TimeSpan.FromHours(8));
        Assert.Null(f.Service.CurrentSessionId);

        await f.Service.StartAsync(Tenant, Employee, SessionProfile.AdminPanel);
        Assert.Equal(f.Sessions.LastIssuedSessionId, f.Service.CurrentSessionId);

        await f.Service.EndAsync(SessionEndReason.UserSignOut);
        Assert.Null(f.Service.CurrentSessionId);
    }

    // ─────────────────────────── qoşqu ─────────────────────────── //

    private sealed class FakeSessionManager : ISessionManager
    {
        public TimeSpan Idle { get; set; } = TimeSpan.FromMinutes(30);
        public TimeSpan Absolute { get; set; } = TimeSpan.FromHours(8);
        public bool ValidationReturnsNull { get; set; }

        /// <summary>Verilibsə <c>CheckAsync</c> bunu qaytarır; yoxsa portun defolt xəritəsi.</summary>
        public SessionCheck? ForcedCheck { get; set; }

        public Guid? LastIssuedSessionId { get; private set; }

        public async Task<SessionCheck> CheckAsync(string token, CancellationToken ct = default)
        {
            if (ForcedCheck is SessionCheck forced) return forced;
            return await ValidateAsync(token, ct) is null ? SessionCheck.Unknown : SessionCheck.Valid;
        }
        public bool RevokeThrows { get; set; }
        public int IssueCount { get; private set; }
        public int RevokeCount { get; private set; }
        public int TouchCount { get; private set; }

        private static readonly DateTimeOffset Issued = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

        public Task<IssuedSession> IssueAsync(
            Guid tenantId, Guid employeeId, SessionProfile profile,
            string? ipAddress = null, string? deviceUuid = null, CancellationToken ct = default)
        {
            IssueCount++;
            LastIssuedSessionId = Guid.NewGuid();
            return Task.FromResult(new IssuedSession(
                Token: Guid.NewGuid().ToString("N"),
                SessionId: LastIssuedSessionId.Value,
                EmployeeId: employeeId,
                TenantId: tenantId,
                Profile: profile,
                IssuedAtUtc: Issued,
                AbsoluteExpiryUtc: Issued + Absolute,
                IdleTimeout: Idle));
        }

        public Task<SessionSnapshot?> ValidateAsync(string token, CancellationToken ct = default)
            => Task.FromResult(ValidationReturnsNull
                ? null
                : new SessionSnapshot(Guid.NewGuid(), Employee, Tenant, SessionProfile.AdminPanel,
                    Issued, Issued, Issued + Absolute));

        public Task TouchAsync(string token, CancellationToken ct = default)
        {
            TouchCount++;
            return Task.CompletedTask;
        }

        public Task RevokeAsync(string token, string? reason = null, CancellationToken ct = default)
        {
            RevokeCount++;
            if (RevokeThrows) throw new InvalidOperationException("şəbəkə xətası");
            return Task.CompletedTask;
        }
    }
}
