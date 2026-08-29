#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC kompas1.md Faza 6 — <see cref="ExecutiveDigestUseCase"/>.
/// Kritik invariantlar:
/// (1) can_configure_executive_digest tələb olunur;
/// (2) daily xülasə eyni gündə iki dəfə göndərilmir (LastSentAt gate);
/// (3) həftəlik xülasə yalnız təyin edilmiş həftə günündə;
/// (4) monthly hələ dəstəklənmir (null qaytarır);
/// (5) boş metrik siyahı sıfır sətirlə göndərilir (heç göndərilməmiş kimi rəftər EDİLMİR).
/// </summary>
public class ExecutiveDigestUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Configure_Blocked_Without_Permission()
    {
        var uc = MakeUc(canConfigure: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.ConfigureAsync(Tenant, Actor, "CEO", DigestFrequency.Daily, new[] { DigestMetric.FineCount }));
    }

    [Fact]
    public async Task Daily_Not_Sent_When_Already_Sent_Today()
    {
        var repo = new InMemoryRepo();
        var config = new ExecutiveDigestConfig(
            id: Guid.NewGuid(), tenantId: Tenant, recipientRole: "CEO",
            frequency: DigestFrequency.Daily,
            metrics: new[] { DigestMetric.FineCount },
            createdBy: Actor,
            lastSentAt: new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero));
        repo.Configs.Add(config);
        var notifier = new SpyNotifier();
        var uc = MakeUc(repo: repo, notifier: notifier);

        var report = await uc.RunAsync(Tenant,
            now: new DateTimeOffset(2026, 3, 10, 20, 0, 0, TimeSpan.Zero),
            scheduledFor: new DateTimeOffset(2026, 3, 10, 20, 0, 0, TimeSpan.Zero));

        Assert.Equal(0, report.Sent);
        Assert.False(notifier.Called);
    }

    [Fact]
    public async Task Daily_Sent_When_LastSent_Was_Yesterday()
    {
        var repo = new InMemoryRepo();
        var config = new ExecutiveDigestConfig(
            id: Guid.NewGuid(), tenantId: Tenant, recipientRole: "CEO",
            frequency: DigestFrequency.Daily,
            metrics: new[] { DigestMetric.FineCount, DigestMetric.OpenExceptionCount },
            createdBy: Actor,
            lastSentAt: new DateTimeOffset(2026, 3, 9, 8, 0, 0, TimeSpan.Zero));
        repo.Configs.Add(config);
        var notifier = new SpyNotifier();
        var uc = MakeUc(repo: repo, notifier: notifier);

        var report = await uc.RunAsync(Tenant,
            now: new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero),
            scheduledFor: new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero));

        Assert.Equal(1, report.Sent);
        Assert.True(notifier.Called);
        Assert.Equal(2, notifier.LinesLast!.Count);
    }

    [Fact]
    public async Task Weekly_Only_On_Configured_Weekday()
    {
        // 2026-03-10 = Çərşənbə axşamı (ISO=2). Cədvəl 1 (Bazar ertəsi) — göndərilməməlidir.
        var repo = new InMemoryRepo();
        repo.Configs.Add(new ExecutiveDigestConfig(
            id: Guid.NewGuid(), tenantId: Tenant, recipientRole: "CEO",
            frequency: DigestFrequency.Weekly,
            metrics: new[] { DigestMetric.FineCount },
            createdBy: Actor));
        var uc = MakeUc(repo: repo);

        var report = await uc.RunAsync(Tenant,
            now: new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero),
            scheduledFor: new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero),
            weeklyWeekdayIso: 1);

        Assert.Equal(0, report.Sent);
    }

    [Fact]
    public async Task Monthly_Never_Scheduled_Yet()
    {
        var repo = new InMemoryRepo();
        repo.Configs.Add(new ExecutiveDigestConfig(
            id: Guid.NewGuid(), tenantId: Tenant, recipientRole: "CEO",
            frequency: DigestFrequency.Monthly,
            metrics: new[] { DigestMetric.FineCount },
            createdBy: Actor));
        var uc = MakeUc(repo: repo);

        var report = await uc.RunAsync(Tenant,
            now: new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero),
            scheduledFor: new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero));

        Assert.Equal(0, report.Sent);
    }

    private static ExecutiveDigestUseCase MakeUc(
        InMemoryRepo? repo = null, SpyNotifier? notifier = null, bool canConfigure = true)
    {
        var perms = canConfigure ? FakePerms.WithFlag(Permission.CanConfigureExecutiveDigest) : FakePerms.None();
        return new ExecutiveDigestUseCase(
            repo ?? new InMemoryRepo(),
            new StubProvider(),
            notifier ?? new SpyNotifier(),
            perms,
            new FakeClock(),
            new NoopAudit());
    }

    private sealed class InMemoryRepo : IExecutiveDigestRepository
    {
        public List<ExecutiveDigestConfig> Configs { get; } = new();
        public Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(Guid t, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ExecutiveDigestConfig>>(Configs.Where(c => c.TenantId == t && (includeInactive || c.IsActive)).ToList());
        public Task<ExecutiveDigestConfig> SaveAsync(ExecutiveDigestConfig entry, CancellationToken ct = default)
        {
            entry.MarkSaved(entry.Id ?? Guid.NewGuid());
            Configs.Add(entry);
            return Task.FromResult(entry);
        }
        public Task DeactivateAsync(Guid t, Guid id, Guid by, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkSentAsync(Guid t, Guid id, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubProvider : IDigestMetricProvider
    {
        public Task<string> MetricValueAsync(Guid t, DigestMetric m, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult("0");
    }

    private sealed class SpyNotifier : IDigestNotifier
    {
        public bool Called { get; private set; }
        public IReadOnlyList<string>? LinesLast { get; private set; }
        public Task DeliverAsync(Guid t, ExecutiveDigestConfig c, DateOnly s, DateOnly e, IReadOnlyList<string> lines, CancellationToken ct = default)
        {
            Called = true; LinesLast = lines;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _g;
        private FakePerms(HashSet<Permission> g) => _g = g;
        public static FakePerms None() => new(new());
        public static FakePerms WithFlag(Permission p) => new(new HashSet<Permission> { p });
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) =>
            Task.FromResult(_g.Contains(PermissionCatalog.FromDbKey(key)));
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
