using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Licensing;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Licensing;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// <see cref="LicenseStatusUseCase"/> invariantları: 15 dəqiqəlik keş, "İndi Yoxla"
/// keşi keçərsiz sayır, untrusted clock-da köhnəlmiş keş üstün tutulur.
/// </summary>
public class LicenseStatusUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset ExpiresAt = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T0 = ExpiresAt.AddDays(-10);

    [Fact]
    public async Task First_Call_Fetches_From_Repository()
    {
        var repo = new Repo(new LicenseTenantRecord(Tenant, ExpiresAt, GraceDays: 5, IsBlockedByVendor: false, LastPaymentAt: null));
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[] { (T0, TimeTrustLevel.ServerVerified) }), new NoopAudit());

        var status = await uc.GetStatusAsync(Tenant);

        Assert.Equal(LicenseState.Active, status.State);
        Assert.Equal(1, repo.CallCount);
    }

    [Fact]
    public async Task Second_Call_Within_15_Minutes_Uses_Cache()
    {
        var repo = new Repo(new LicenseTenantRecord(Tenant, ExpiresAt, GraceDays: 5, IsBlockedByVendor: false, LastPaymentAt: null));
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[]
        {
            (T0, TimeTrustLevel.ServerVerified),
            (T0.AddMinutes(10), TimeTrustLevel.ServerVerified),
        }), new NoopAudit());

        await uc.GetStatusAsync(Tenant);
        var second = await uc.GetStatusAsync(Tenant);

        Assert.Equal(1, repo.CallCount);
        Assert.Equal(LicenseState.Active, second.State);
    }

    [Fact]
    public async Task Call_After_15_Minutes_Refreshes()
    {
        var repo = new Repo(new LicenseTenantRecord(Tenant, ExpiresAt, GraceDays: 5, IsBlockedByVendor: false, LastPaymentAt: null));
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[]
        {
            (T0, TimeTrustLevel.ServerVerified),
            (T0.AddMinutes(16), TimeTrustLevel.ServerVerified),
        }), new NoopAudit());

        await uc.GetStatusAsync(Tenant);
        await uc.GetStatusAsync(Tenant);

        Assert.Equal(2, repo.CallCount);
    }

    [Fact]
    public async Task ForceRefresh_Bypasses_Fresh_Cache()
    {
        var repo = new Repo(new LicenseTenantRecord(Tenant, ExpiresAt, GraceDays: 5, IsBlockedByVendor: false, LastPaymentAt: null));
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[]
        {
            (T0, TimeTrustLevel.ServerVerified),
            (T0.AddMinutes(1), TimeTrustLevel.ServerVerified),
        }), new NoopAudit());

        await uc.GetStatusAsync(Tenant);
        await uc.ForceRefreshAsync(Tenant);

        Assert.Equal(2, repo.CallCount);
    }

    [Fact]
    public async Task Untrusted_Clock_Falls_Back_To_Stale_Cache()
    {
        var repo = new Repo(new LicenseTenantRecord(Tenant, ExpiresAt, GraceDays: 5, IsBlockedByVendor: false, LastPaymentAt: null));
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[]
        {
            (T0, TimeTrustLevel.ServerVerified),
            (T0.AddMinutes(30), TimeTrustLevel.Untrusted),
        }), new NoopAudit());

        var first = await uc.GetStatusAsync(Tenant);
        var second = await uc.GetStatusAsync(Tenant);

        Assert.Equal(1, repo.CallCount);
        Assert.Equal(first.State, second.State);
    }

    [Fact]
    public async Task Untrusted_Clock_Without_Cache_Throws()
    {
        var repo = new Repo(new LicenseTenantRecord(Tenant, ExpiresAt, GraceDays: 5, IsBlockedByVendor: false, LastPaymentAt: null));
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[] { (T0, TimeTrustLevel.Untrusted) }), new NoopAudit());

        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.GetStatusAsync(Tenant));
    }

    [Fact]
    public async Task Missing_Tenant_Record_Throws()
    {
        var repo = new Repo(record: null);
        var uc = new LicenseStatusUseCase(repo, new QueueClock(new[] { (T0, TimeTrustLevel.ServerVerified) }), new NoopAudit());

        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.GetStatusAsync(Tenant));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private sealed class Repo : ILicenseTenantRepository
    {
        private readonly LicenseTenantRecord? _record;
        public int CallCount { get; private set; }
        public Repo(LicenseTenantRecord? record) => _record = record;

        public Task<LicenseTenantRecord?> GetAsync(Guid tenantId, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(_record);
        }
    }

    private sealed class QueueClock : IServerClock
    {
        private readonly Queue<(DateTimeOffset, TimeTrustLevel)> _values;
        public QueueClock(IEnumerable<(DateTimeOffset, TimeTrustLevel)> values) => _values = new(values);
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
        {
            var (t, trust) = _values.Count > 0 ? _values.Dequeue() : _values.Peek();
            return Task.FromResult((t, trust));
        }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
