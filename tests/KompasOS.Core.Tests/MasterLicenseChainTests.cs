using System;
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

/// <summary>
/// LİSENZİYA ZƏNCİRİNİN SON HALQASI — <b>panel müştərinin öz bazasına yazır.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> Master paneli statusu YALNIZ vendor bazasında dəyişirdi. Müştəri
/// tətbiqi isə lisenziyanı ÖZ bazasından (<c>kompasos.license_tenants</c>) oxuyur — həmin
/// oxu yolu qəsdən oflayn işləyir və vendor serverindən asılı deyil. Nəticə: paneldə
/// «bloklandı» yazılırdı, müştəri isə heç nə hiss etmirdi. Yəni monetizasiyanın icra
/// mexanizmi ƏSLİNDƏ İŞLƏMİRDİ — abunəni dayandıran müştəri proqramdan istifadəyə davam
/// edirdi.
/// </para>
///
/// <para>
/// Bu testlər üç qaydanı qoruyur: (1) status dəyişikliyi müştəriyə YAYILIR, (2) yayım
/// nəticəsi GİZLƏDİLMİR (növbədə qalan yazı «oldu» sayılmır), (3) vendor statusları
/// müştəri enum-una düzgün xəritələnir.
/// </para>
/// </summary>
public class MasterLicenseChainTests
{
    private static readonly Guid Master = new("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid Tenant = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset T0 = new(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Reason = "Ödəniş 45 gün gecikdi, müqavilə şərtlərinə əsasən dayandırılır.";

    // ─────────────── 1) yayım baş verir ───────────────

    /// <summary>Status dəyişəndə müştərinin bazasına MÜTLƏQ yazılır.</summary>
    [Fact]
    public async Task Blocking_a_tenant_pushes_the_new_state_to_the_customer_database()
    {
        var (uc, writer) = Make();

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant, TenantSubscriptionStatus.Blocked, Reason);

        Assert.Equal(MasterOperationOutcome.Ok, r.Outcome);
        var push = Assert.Single(writer.Pushes);
        Assert.Equal(Tenant, push.TenantId);
        Assert.Equal(TenantLicenseState.Deactivated, push.DesiredStatus);
        Assert.Equal(Reason, push.Reason);
        Assert.Equal(Master, push.ActorId);
    }

    /// <summary>
    /// Bitmə anı və güzəşt günləri də ötürülür — müştəri tərəfi qapını məhz bu iki dəyərlə
    /// hesablayır. Ötürülməsəydi, uzatma əməliyyatı müştəridə heç nə dəyişməzdi.
    /// </summary>
    [Fact]
    public async Task The_push_carries_the_expiry_and_grace_window()
    {
        var (uc, writer) = Make();

        await uc.SetSubscriptionStatusAsync(Master, Tenant, TenantSubscriptionStatus.Grace, Reason);

        var push = Assert.Single(writer.Pushes);
        Assert.Equal(T0.AddDays(30), push.ExpiresAt);
        Assert.Equal(7, push.GraceDays);
    }

    /// <summary>Kill-switch İCRASI da müştəriyə yayılır — əks halda «icra olundu» yalnız vendorda qalar.</summary>
    [Fact]
    public async Task Executing_a_kill_switch_pushes_deactivation_to_the_customer()
    {
        var (uc, writer, repo) = MakeWithRepo(new[] { T0, T0.AddDays(31) });   // 1) sifariş anı, 2) icra anı

        var issued = await uc.IssueKillSwitchAsync(
            Master, Tenant, T0.AddDays(30), "https://vendor.example/exports/a.zip",
            "Müqavilə pozuntusu — vendor rekvizitləri saxta cihaza kopyalanıb, forensik araşdırma bunu təsdiqləyib; hesabat NDA çərçivəsində saxlanılır və hüquq şöbəsi ilə razılaşdırılıb.");
        Assert.Equal(MasterOperationOutcome.Ok, issued.Outcome);

        var executed = await uc.ExecuteKillSwitchAsync(Master, issued.Order!.Id);

        Assert.Equal(MasterOperationOutcome.Ok, executed.Outcome);
        Assert.Equal(TenantLicensePushOutcome.Delivered, executed.TenantPush!.Outcome);
        Assert.Equal(TenantLicenseState.Deactivated, writer.Pushes[^1].DesiredStatus);
        Assert.Equal(TenantSubscriptionStatus.KillSwitched, repo.Get(Tenant)!.Status);
    }

    // ─────────────── 2) nəticə gizlədilmir ───────────────

    /// <summary>
    /// Müştəri əlçatan deyilsə nəticə <c>Queued</c> qayıdır və çağırana ÇATIR. Sükutla
    /// «oldu» demək panelin yalan danışması olardı: operator müştərinin bloklandığını
    /// sanardı, halbuki proqram işləməyə davam edir.
    /// </summary>
    [Fact]
    public async Task An_offline_customer_is_reported_as_queued_not_as_success()
    {
        var (uc, writer) = Make();
        writer.NextOutcome = TenantLicensePushOutcome.Queued;

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant, TenantSubscriptionStatus.Blocked, Reason);

        // Vendor tərəfi UĞURLUDUR — abunəlik dəyişdi və audit yazıldı…
        Assert.Equal(MasterOperationOutcome.Ok, r.Outcome);
        // …lakin müştəridə HƏLƏ qüvvədə deyil.
        Assert.Equal(TenantLicensePushOutcome.Queued, r.TenantPush!.Outcome);
    }

    /// <summary>
    /// Yazı portu ümumiyyətlə qurulmayıbsa nəticə <c>NoEndpoint</c>-dir — <c>null</c> yox.
    /// <c>null</c> qaytarsaydıq çağıran «yayım lazım deyildi» ilə «yayım baş tutmadı»
    /// hallarını ayıra bilməzdi.
    /// </summary>
    [Fact]
    public async Task Without_a_writer_the_result_says_so_out_loud()
    {
        var (uc, _) = Make(withWriter: false);

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant, TenantSubscriptionStatus.Blocked, Reason);

        Assert.Equal(MasterOperationOutcome.Ok, r.Outcome);
        Assert.NotNull(r.TenantPush);
        Assert.Equal(TenantLicensePushOutcome.NoEndpoint, r.TenantPush!.Outcome);
    }

    /// <summary>Yayımın nəticəsi YERLİ auditə də düşür — «niyə müştəridə görünmür?» sualı izlənə bilsin.</summary>
    [Fact]
    public async Task The_push_outcome_is_audited()
    {
        var (uc, writer, _, audit) = MakeWithAudit();
        writer.NextOutcome = TenantLicensePushOutcome.Queued;

        await uc.SetSubscriptionStatusAsync(Master, Tenant, TenantSubscriptionStatus.Blocked, Reason);

        Assert.Contains(audit.Actions, a => a.StartsWith("master.license.push:", StringComparison.Ordinal)
                                         && a.EndsWith("Queued", StringComparison.Ordinal));
    }

    /// <summary>Əməliyyat rədd edilibsə (tapılmadı) yayım OLMAMALIDIR.</summary>
    [Fact]
    public async Task A_rejected_operation_never_touches_the_customer_database()
    {
        var (uc, writer, _) = MakeWithRepo(seed: false);

        var r = await uc.SetSubscriptionStatusAsync(Master, Tenant, TenantSubscriptionStatus.Blocked, Reason);

        Assert.Equal(MasterOperationOutcome.NotFound, r.Outcome);
        Assert.Empty(writer.Pushes);
    }

    // ─────────────── 3) xəritələmə ───────────────

    /// <summary>
    /// Vendor tərəfindəki BEŞ vəziyyət → müştəri bazasının ÜÇ enum dəyəri.
    ///
    /// <para>
    /// <b>Ən vacib sətir <c>Expired</c>-dir:</b> o, <c>DEAKTIV</c> DEYİL. Müddəti bitmiş
    /// lisenziya güzəşt pəncərəsi ilə birlikdə işləyir — müştəri tərəfi <c>expires_at</c> +
    /// <c>grace_period_days</c> hesabını özü aparır. <c>DEAKTIV</c> yazsaydıq güzəşt heç vaxt
    /// işləməzdi və ödənişi bir gün gecikən müştəri dərhal bağlanardı.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(TenantSubscriptionStatus.Active, TenantLicenseState.Active)]
    [InlineData(TenantSubscriptionStatus.Grace, TenantLicenseState.PaymentPending)]
    [InlineData(TenantSubscriptionStatus.Expired, TenantLicenseState.PaymentPending)]
    [InlineData(TenantSubscriptionStatus.Blocked, TenantLicenseState.Deactivated)]
    [InlineData(TenantSubscriptionStatus.KillSwitched, TenantLicenseState.Deactivated)]
    public void Vendor_statuses_map_onto_the_three_customer_states(
        TenantSubscriptionStatus vendor, TenantLicenseState expected) =>
        Assert.Equal(expected, MasterLicensePanelUseCase.MapToTenantState(vendor));

    /// <summary>
    /// Naməlum vəziyyət FAIL-CLOSED oxunur. Gələcəkdə yeni status əlavə edən şəxs xəritəni
    /// yeniləməyi unutsa, müştəri «aktiv» qalmamalıdır — səhvin qiyməti bloklanmış müştərinin
    /// işləməyə davam etməsidir.
    /// </summary>
    [Fact]
    public void An_unknown_vendor_status_maps_to_deactivated_not_active() =>
        Assert.Equal(TenantLicenseState.Deactivated,
            MasterLicensePanelUseCase.MapToTenantState((TenantSubscriptionStatus)99));

    // ─────────────── qurğu ───────────────

    private static (MasterLicensePanelUseCase Uc, RecordingWriter Writer) Make(bool withWriter = true)
    {
        var (uc, writer, _, _) = Build(withWriter, new[] { T0 }, seed: true);
        return (uc, writer);
    }

    private static (MasterLicensePanelUseCase Uc, RecordingWriter Writer, Repo Repo) MakeWithRepo(
        DateTimeOffset[]? times = null, bool seed = true)
    {
        var (uc, writer, repo, _) = Build(true, times ?? new[] { T0 }, seed);
        return (uc, writer, repo);
    }

    private static (MasterLicensePanelUseCase Uc, RecordingWriter Writer, Repo Repo, RecordingAudit Audit)
        MakeWithAudit() => Build(true, new[] { T0 }, seed: true);

    private static (MasterLicensePanelUseCase, RecordingWriter, Repo, RecordingAudit) Build(
        bool withWriter, DateTimeOffset[] times, bool seed)
    {
        var repo = new Repo();
        if (seed) repo.Seed(new TenantSubscription(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), 7));

        var writer = new RecordingWriter();
        var audit = new RecordingAudit();
        var uc = new MasterLicensePanelUseCase(
            repo, new AlwaysMaster(Master), new QueueClock(times), new NoopDispatcher(),
            audit, new NoopVendorAudit(), withWriter ? writer : null);
        return (uc, writer, repo, audit);
    }

    private sealed class RecordingWriter : ITenantLicenseWriter
    {
        public readonly List<TenantLicensePush> Pushes = new();
        public TenantLicensePushOutcome NextOutcome { get; set; } = TenantLicensePushOutcome.Delivered;

        public Task<TenantLicensePushResult> PushAsync(TenantLicensePush push, CancellationToken ct = default)
        {
            Pushes.Add(push);
            return Task.FromResult(new TenantLicensePushResult(NextOutcome, NextOutcome.ToString()));
        }

        public Task<int> DrainPendingAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task<TenantEndpointRegistration> RegisterEndpointAsync(
            Guid tenantId, string postgresDsn, Guid masterActorId, CancellationToken ct = default) =>
            Task.FromResult(new TenantEndpointRegistration("host:5432", false));

        public Task<IReadOnlyList<TenantLicenseDelivery>> ListDeliveriesAsync(
            Guid tenantId, int limit = 20, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantLicenseDelivery>>(Array.Empty<TenantLicenseDelivery>());
    }

    private sealed class Repo : IVendorSubscriptionRepository
    {
        private readonly Dictionary<Guid, TenantSubscription> _subs = new();
        private readonly Dictionary<Guid, KillSwitchOrder> _orders = new();

        public void Seed(TenantSubscription s) => _subs[s.TenantId] = s;
        public TenantSubscription? Get(Guid tenantId) => _subs.TryGetValue(tenantId, out var s) ? s : null;

        public Task<IReadOnlyList<TenantSubscription>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantSubscription>>(_subs.Values.ToArray());
        public Task<TenantSubscription?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(_subs.TryGetValue(tenantId, out var s) ? s : null);
        public Task SaveAsync(TenantSubscription s, CancellationToken ct = default)
        { _subs[s.TenantId] = s; return Task.CompletedTask; }
        public Task<KillSwitchOrder?> GetKillSwitchOrderAsync(Guid orderId, CancellationToken ct = default) =>
            Task.FromResult(_orders.TryGetValue(orderId, out var o) ? o : null);
        public Task SaveKillSwitchOrderAsync(KillSwitchOrder o, CancellationToken ct = default)
        { _orders[o.Id] = o; return Task.CompletedTask; }
        public Task SaveUpdateBroadcastAsync(UpdateBroadcast b, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class AlwaysMaster : IMasterAuthGuard
    {
        private readonly Guid _allowed;
        public AlwaysMaster(Guid allowed) => _allowed = allowed;
        public Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(actorId == _allowed);
    }

    private sealed class QueueClock : IServerClock
    {
        private readonly Queue<DateTimeOffset> _times;
        public QueueClock(DateTimeOffset[] times) => _times = new Queue<DateTimeOffset>(times);
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_times.Count > 0 ? _times.Dequeue() : T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public readonly List<string> Actions = new();
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default)
        { Actions.Add(a); return Task.CompletedTask; }
    }

    private sealed class NoopVendorAudit : IVendorAuditLog
    {
        public Task WriteImmutableAsync(string a, Guid? m, CancellationToken ct = default) => Task.CompletedTask;
    }
}
