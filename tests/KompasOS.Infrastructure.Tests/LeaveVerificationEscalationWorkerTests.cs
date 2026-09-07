using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using LeaveRequest = KompasOS.Core.Domain.Leaves.LeaveRequest;   // UseCases-də eyni adlı DTO var
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// TAPINTI #14 — <b>45 dəqiqəlik eskalasiya produksiyada heç vaxt işə düşmürdü.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>LeaveRequest.EscalateTimeout</c> tam yazılmışdı, lakin onu
/// çağıran heç bir produksiya kodu yox idi (yalnız testlər). Nəticədə
/// <c>TIMEOUT_ESCALATED</c> ƏLÇATMAZ vəziyyət idi və use-case-dəki
/// <c>allowTimeoutOverride</c> qolu həmişə <c>false</c> qalırdı: kamera operatoru
/// olmayanda HR_Admin/CEO təsdiq edə bilmirdi, işçinin açıq icazəsi isə əbədi qalırdı
/// (nə yeni icazə aça bilirdi, nə şifti bağlaya). <c>VERIFICATION_TIMEOUT_MINUTES</c>
/// Root parametri də heç yerdə oxunmurdu.
/// </para>
/// </summary>
public class LeaveVerificationEscalationWorkerTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000e001");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-00000000e002");
    private static readonly Guid Store = new("cccccccc-0000-0000-0000-00000000e003");
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_request_waiting_longer_than_the_timeout_is_escalated()
    {
        var repo = new Repo(Claimed(T0));
        var worker = Make(repo, T0.AddMinutes(50));

        var count = await worker.RunOneTenantAsync(Tenant, T0.AddMinutes(50), CancellationToken.None);

        Assert.Equal(1, count);
        Assert.Equal(LeaveStatus.TimeoutEscalated, repo.Rows[0].Status);
        Assert.Single(repo.Saved);
    }

    [Fact]
    public async Task A_request_still_inside_the_window_is_left_alone()
    {
        var repo = new Repo(Claimed(T0));
        var worker = Make(repo, T0.AddMinutes(44));

        var count = await worker.RunOneTenantAsync(Tenant, T0.AddMinutes(44), CancellationToken.None);

        Assert.Equal(0, count);
        Assert.Equal(LeaveStatus.PendingReturnVerification, repo.Rows[0].Status);
        Assert.Empty(repo.Saved);
    }

    /// <summary>İkinci tur eyni sətri TƏKRAR eskalasiya etmir — bildiriş ikiləşməməlidir.</summary>
    [Fact]
    public async Task The_second_pass_is_a_no_op()
    {
        var repo = new Repo(Claimed(T0));
        var worker = Make(repo, T0.AddMinutes(50));

        await worker.RunOneTenantAsync(Tenant, T0.AddMinutes(50), CancellationToken.None);
        var second = await worker.RunOneTenantAsync(Tenant, T0.AddMinutes(60), CancellationToken.None);

        Assert.Equal(0, second);
        Assert.Single(repo.Saved);
    }

    /// <summary>
    /// Qüsurlu (≤0) hədd SPEC defoltuna düşür. Sıfır hədd HƏR gözləyən sətri dərhal
    /// eskalasiya edərdi — bir korlanmış konfiqurasiya sətri bütün növbəni ⚠️ edərdi.
    /// </summary>
    [Fact]
    public async Task A_zero_timeout_limit_falls_back_to_the_spec_default()
    {
        var repo = new Repo(Claimed(T0));
        var worker = Make(repo, T0.AddMinutes(10), timeoutMinutes: 0);

        var count = await worker.RunOneTenantAsync(Tenant, T0.AddMinutes(10), CancellationToken.None);

        Assert.Equal(0, count);   // 10 dəqiqə < 45 (defolt)
    }

    /// <summary>Kod defoltu <see cref="DefaultLimits"/> sətri ilə eyni rəqəm olmalıdır.</summary>
    [Fact]
    public async Task The_code_default_matches_the_system_limits_row()
    {
#pragma warning disable CS0618 // tenant-siz oxu: yalnız DEFOLT sətri yoxlanılır
        var fromLimits = await new DefaultOnlySystemLimits()
            .GetIntAsync(SystemLimitKey.VerificationTimeoutMinutes);
#pragma warning restore CS0618

        Assert.Equal(LeaveVerificationEscalationWorker.DefaultVerificationTimeoutMinutes, fromLimits);
    }

    // ─────────────── qoşqular ───────────────

    private static LeaveRequest Claimed(DateTimeOffset at)
    {
        var r = LeaveRequest.Open(
            Guid.NewGuid(), Tenant, Emp, Store, at, employeeIsInStore: true,
            leaveTypeId: null, allowanceMinutes: 30, ntpVerified: true);
        r.ClaimReturn(at);
        r.CollectEvents();
        return r;
    }

    private static LeaveVerificationEscalationWorker Make(
        Repo repo, DateTimeOffset now, int timeoutMinutes = 45) =>
        new(repo,
            new FixedLimits(timeoutMinutes),
            new FixedClock(now),
            new UnusedConfig(),
            new NoopDispatcher(),
            NullLogger<LeaveVerificationEscalationWorker>.Instance);

    private sealed class Repo : ILeaveRequestRepository
    {
        public List<LeaveRequest> Rows { get; }
        public List<Guid> Saved { get; } = new();

        public Repo(params LeaveRequest[] rows) => Rows = new List<LeaveRequest>(rows);

        public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
            Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
        {
            // Real repo YALNIZ 🟡 sətirləri qaytarır — qoşqu eyni süzgəci tətbiq edir,
            // əks halda «ikinci tur no-op» testi qaydanı deyil, qoşqunu yoxlayardı.
            var open = new List<LeaveRequest>();
            foreach (var r in Rows)
                if (r.Status == LeaveStatus.PendingReturnVerification) open.Add(r);
            return Task.FromResult<IReadOnlyList<LeaveRequest>>(open);
        }

        public Task SaveAsync(LeaveRequest request, CancellationToken ct = default)
        { Saved.Add(request.Id); return Task.CompletedTask; }

        public Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<LeaveRequest?>(null);
        public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<LeaveRequest?>(null);
        public Task<LeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult<LeaveRequest?>(null);
        public Task<IReadOnlyList<LeaveRequest>> ListAwaitingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> stores, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequest>>(Array.Empty<LeaveRequest>());
    }

    private sealed class FixedLimits : ISystemLimits
    {
        private readonly int _timeout;
        private readonly ISystemLimits _fallback = new DefaultOnlySystemLimits();
        public FixedLimits(int timeout) => _timeout = timeout;

#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => _fallback.GetStringAsync(key, ct);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => key == SystemLimitKey.VerificationTimeoutMinutes
                ? new ValueTask<int>(_timeout)
                : _fallback.GetIntAsync(key, ct);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => _fallback.GetDecimalAsync(key, ct);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => _fallback.GetBoolAsync(key, ct);
#pragma warning restore CS0618
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    /// <summary>Konfiqurasiya YALNIZ tenant siyahısı üçün lazımdır — bu testlərdə çağırılmır.</summary>
    private sealed class UnusedConfig : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<KompasConfig?>(null);
    }
}
