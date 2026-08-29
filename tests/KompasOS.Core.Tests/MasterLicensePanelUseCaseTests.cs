using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — <see cref="MasterLicensePanelUseCase"/> invariantları:
/// yalnız Master aktoru, ikili audit yolu, kill-switch şərtləri, forced-update əmri.</summary>
public class MasterLicensePanelUseCaseTests
{
    private static readonly Guid Master = new("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid Outsider = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Tenant = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset T0 = new(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
    private const string LongReason =
        "Müqavilə pozuntusu — vendor rekvizitləri saxta cihaza kopyalanıb, forensik tərəfindən aşkar edildi, "
      + "detallı hesabat NDA çərçivəsində saxlanılır və hüquq şöbəsi ilə razılaşdırılıb.";
    private const string ExportUrl = "https://vendor.example/exports/tenant-abc.zip";

    // ─────────────────────────── AUTH ─────────────────────────── //

    [Fact]
    public async Task List_Blocked_When_Not_Master_Actor()
    {
        var (uc, _, _, _) = MakeUc(masterActor: Master);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.ListTenantsAsync(Outsider));
    }

    [Fact]
    public async Task List_Writes_Dual_Audit()
    {
        var (uc, _, localAudit, vendorAudit) = MakeUc(masterActor: Master);
        _ = await uc.ListTenantsAsync(Master);
        Assert.Single(localAudit.Actions);
        Assert.Single(vendorAudit.Actions);
    }

    // ─────────────────────────── SET STATUS ─────────────────────────── //

    [Fact]
    public async Task SetStatus_NotFound_Returns_NotFound()
    {
        var (uc, _, _, _) = MakeUc(masterActor: Master);
        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant,
            TenantSubscriptionStatus.Grace, "borc gecikməsi");
        Assert.Equal(MasterOperationOutcome.NotFound, r.Outcome);
    }

    [Fact]
    public async Task SetStatus_Changes_Subscription_And_Dispatches_Event()
    {
        var (uc, repo, localAudit, vendorAudit) = MakeUc(masterActor: Master);
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant,
            TenantSubscriptionStatus.Grace, "borc gecikməsi");

        Assert.Equal(MasterOperationOutcome.Ok, r.Outcome);
        Assert.Equal(TenantSubscriptionStatus.Grace, r.Subscription!.Status);
        // İkili audit: hər ikisində "status.changed" yazısı var.
        Assert.Contains(localAudit.Actions, a => a.StartsWith("master.status.changed"));
        Assert.Contains(vendorAudit.Actions, a => a.StartsWith("master.status.changed"));
    }

    [Fact]
    public async Task SetStatus_KillSwitched_Blocked_Direct_Route()
    {
        // Kill-switch birbaşa SetStatus ilə tətbiq edilə bilməz — Domain aqreqatı bloklayır.
        var (uc, repo, _, _) = MakeUc(masterActor: Master);
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant,
            TenantSubscriptionStatus.KillSwitched, "kill-switch cəhdi əlbəttə uğursuz");
        Assert.Equal(MasterOperationOutcome.InvalidState, r.Outcome);
    }

    // ─────────────────────────── FORCED UPDATE ─────────────────────────── //

    [Fact]
    public async Task Forced_Update_Emits_Broadcast_With_Dual_Audit()
    {
        var (uc, repo, localAudit, vendorAudit) = MakeUc(masterActor: Master);
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var r = await uc.TriggerForcedUpdateAsync(Master, Tenant, "1.2.0", T0.AddHours(1));
        Assert.Equal(MasterOperationOutcome.Ok, r.Outcome);
        Assert.Single(repo.SavedBroadcasts);
        Assert.Contains(localAudit.Actions, a => a.StartsWith("master.forced_update"));
        Assert.Contains(vendorAudit.Actions, a => a.StartsWith("master.forced_update"));
    }

    // ─────────────────────────── KILL-SWITCH ─────────────────────────── //

    [Fact]
    public async Task Kill_Switch_Rejected_Without_Export_Url()
    {
        // Şərt 2: data export URL boşdursa qəbul edilmir. Ayrıca audit sətri qeyd olunur.
        var (uc, repo, _, vendorAudit) = MakeUc(masterActor: Master);
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var r = await uc.IssueKillSwitchAsync(Master, Tenant, T0.AddHours(48),
            dataExportUrl: "", reason: LongReason);

        Assert.Equal(MasterOperationOutcome.InvalidState, r.Outcome);
        Assert.Contains(vendorAudit.Actions, a => a.StartsWith("master.kill_switch.rejected"));
    }

    [Fact]
    public async Task Kill_Switch_Rejected_When_Reason_Too_Short()
    {
        var (uc, repo, _, _) = MakeUc(masterActor: Master);
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var r = await uc.IssueKillSwitchAsync(Master, Tenant, T0.AddHours(48),
            ExportUrl, reason: "qısa səbəb");

        Assert.Equal(MasterOperationOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Kill_Switch_Issue_Then_Execute_Marks_Subscription()
    {
        var (uc, repo, _, vendorAudit) = MakeUc(masterActor: Master,
            times: new[] { T0, T0.AddHours(48) });
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var issue = await uc.IssueKillSwitchAsync(Master, Tenant, T0.AddHours(48), ExportUrl, LongReason);
        Assert.Equal(MasterOperationOutcome.Ok, issue.Outcome);
        Assert.Contains(vendorAudit.Actions, a => a.StartsWith("master.kill_switch.sealed"));

        var exec = await uc.ExecuteKillSwitchAsync(Master, issue.Order!.Id);
        Assert.Equal(MasterOperationOutcome.Ok, exec.Outcome);
        Assert.Equal(TenantSubscriptionStatus.KillSwitched, repo.Get(Tenant)!.Status);
    }

    [Fact]
    public async Task Kill_Switch_Rolls_Back_When_Vendor_Audit_Fails()
    {
        // Uzaq audit throw etsə əmr saxlanmır — audit əməliyyatın bir hissəsidir (SPEC şəffaflıq).
        var repo = new Repo();
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));
        var uc = new MasterLicensePanelUseCase(repo,
            new AlwaysMaster(Master),
            new QueueClock(new[] { T0 }, TimeTrustLevel.ServerVerified),
            new NoopDispatcher(), new RecordingAudit(),
            new FailingVendorAudit());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.IssueKillSwitchAsync(Master, Tenant, T0.AddHours(48), ExportUrl, LongReason));
        Assert.Empty(repo.SavedKillSwitchOrders);
    }

    // ─────────────────────────── CLOCK ─────────────────────────── //

    [Fact]
    public async Task Untrusted_Clock_Blocks_Status_Change()
    {
        var (uc, repo, _, _) = MakeUc(masterActor: Master, trust: TimeTrustLevel.Untrusted);
        repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant,
            TenantSubscriptionStatus.Grace, "borc gecikməsi əsassız");
        Assert.Equal(MasterOperationOutcome.UntrustedClock, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static (MasterLicensePanelUseCase uc, Repo repo, RecordingAudit local, RecordingVendorAudit vendor)
        MakeUc(Guid masterActor,
               TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
               DateTimeOffset[]? times = null)
    {
        var repo = new Repo();
        var local = new RecordingAudit();
        var vendor = new RecordingVendorAudit();
        var uc = new MasterLicensePanelUseCase(
            repo,
            new AlwaysMaster(masterActor),
            new QueueClock(times ?? new[] { T0 }, trust),
            new NoopDispatcher(), local, vendor);
        return (uc, repo, local, vendor);
    }

    private sealed class Repo : IVendorSubscriptionRepository
    {
        private readonly ConcurrentDictionary<Guid, TenantSubscription> _subs = new();
        private readonly ConcurrentDictionary<Guid, KillSwitchOrder> _orders = new();
        public readonly List<UpdateBroadcast> SavedBroadcasts = new();
        public IReadOnlyCollection<KillSwitchOrder> SavedKillSwitchOrders => _orders.Values.ToArray();

        public void Seed(TenantSubscription s) => _subs[s.TenantId] = s;
        public TenantSubscription? Get(Guid tenantId) => _subs.TryGetValue(tenantId, out var s) ? s : null;

        public Task<IReadOnlyList<TenantSubscription>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantSubscription>>(_subs.Values.ToArray());
        public Task<TenantSubscription?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(_subs.TryGetValue(tenantId, out var s) ? s : null);
        public Task SaveAsync(TenantSubscription s, CancellationToken ct = default) { _subs[s.TenantId] = s; return Task.CompletedTask; }
        public Task<KillSwitchOrder?> GetKillSwitchOrderAsync(Guid orderId, CancellationToken ct = default) =>
            Task.FromResult(_orders.TryGetValue(orderId, out var o) ? o : null);
        public Task SaveKillSwitchOrderAsync(KillSwitchOrder o, CancellationToken ct = default) { _orders[o.Id] = o; return Task.CompletedTask; }
        public Task SaveUpdateBroadcastAsync(UpdateBroadcast b, CancellationToken ct = default) { SavedBroadcasts.Add(b); return Task.CompletedTask; }
    }

    private sealed class AlwaysMaster : IMasterAuthGuard
    {
        private readonly Guid _allowed;
        public AlwaysMaster(Guid allowed) { _allowed = allowed; }
        public Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(actorId == _allowed);
    }

    private sealed class QueueClock : IServerClock
    {
        private readonly Queue<DateTimeOffset> _times;
        private readonly TimeTrustLevel _trust;
        public QueueClock(DateTimeOffset[] times, TimeTrustLevel trust)
        {
            _times = new Queue<DateTimeOffset>(times);
            _trust = trust;
        }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
        {
            var t = _times.Count > 0 ? _times.Dequeue() : T0;
            return Task.FromResult((t, _trust));
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public readonly List<string> Actions = new();
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default)
        { Actions.Add(a); return Task.CompletedTask; }
    }

    private sealed class RecordingVendorAudit : IVendorAuditLog
    {
        public readonly List<string> Actions = new();
        public Task WriteImmutableAsync(string a, Guid? m, CancellationToken ct = default)
        { Actions.Add(a); return Task.CompletedTask; }
    }

    private sealed class FailingVendorAudit : IVendorAuditLog
    {
        public Task WriteImmutableAsync(string a, Guid? m, CancellationToken ct = default) =>
            throw new InvalidOperationException("Vendor audit əlaqəsi kəsildi.");
    }
}
