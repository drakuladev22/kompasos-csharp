#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 3 — <see cref="ShiftSwapUseCase"/> invariantları:
/// self-approval qadağası, manager note statusu dəyişmir, qərar terminaldır.</summary>
public class ShiftSwapUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Manager = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Approver = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Store = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateOnly Day = new(2026, 3, 5);
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Submit_Short_Reason_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.SubmitAsync(Tenant, Emp, Day, "abc");
        Assert.Equal(ShiftSwapOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Submit_Creates_Pending_Request()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var r = await uc.SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");
        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
        Assert.Equal(SwapStatus.PendingApproval, r.Request!.Status);
    }

    [Fact]
    public async Task AttachManagerNote_Keeps_Status_Pending()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");
        var r = await uc.AttachManagerNoteAsync(Tenant, s.Request!.Id, Manager, "tövsiyə var");
        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
        Assert.Equal(SwapStatus.PendingApproval, r.Request!.Status);
        Assert.Equal(Manager, r.Request.ManagerId);
    }

    [Fact]
    public async Task Employee_Cannot_Approve_Own_Request()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");
        var r = await uc.ApproveAsync(Tenant, s.Request!.Id, Emp);
        Assert.Equal(ShiftSwapOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Approve_Then_Second_Decision_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");
        var first = await uc.ApproveAsync(Tenant, s.Request!.Id, Approver);
        Assert.Equal(ShiftSwapOutcome.Ok, first.Outcome);

        var second = await uc.RejectAsync(Tenant, s.Request.Id, Approver, "yenidən rədd səbəbi");
        Assert.Equal(ShiftSwapOutcome.InvalidState, second.Outcome);
    }

    [Fact]
    public async Task Reject_Requires_MinDecisionReason()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");
        var r = await uc.RejectAsync(Tenant, s.Request!.Id, Approver, "qısa");
        Assert.Equal(ShiftSwapOutcome.InvalidState, r.Outcome);
    }

    /// <summary>
    /// TAPINTI #27 — <b>köhnəlmiş sorğu təsdiqlənə bilməz.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> keçmiş tarix qapısı YALNIZ göndərmə yolunda idi. Növbədə bir
    /// həftə qalmış sorğu təsdiqlənəndə <c>ApplyAssignmentAsync</c> ARTIQ İŞLƏNMİŞ günü
    /// istirahət gününə çevirirdi. Bu, sadəcə təqvim səhvi deyil: həmin günün gecikmə
    /// hesablamasının istinad nöqtəsi (planlaşdırılmış başlanğıc) itir və cərimə səhv
    /// hesablanır — kodun öz şərhi bu zərəri artıq təsvir edirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_Stale_Request_Cannot_Be_Approved_After_Its_Target_Date()
    {
        var repo = new Repo();
        var submitted = await MakeUc(repo).SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");

        // Saat hədəf tarixdən SONRAYA irəliləyir — sorğu növbədə qalıb.
        var later = new ShiftSwapUseCase(repo,
            new StaticClock(new DateTimeOffset(2026, 3, 6, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified),
            new NoopDispatcher(), new NoopAudit(), new AllowAllPermissions());

        var r = await later.ApproveAsync(Tenant, submitted.Request!.Id, Approver);

        Assert.Equal(ShiftSwapOutcome.PastDate, r.Outcome);
        Assert.Equal(SwapStatus.PendingApproval, repo.All[submitted.Request.Id].Status);
    }

    /// <summary>Hədəf günün ÖZÜ hələ qanuni təsdiq günüdür — sərhəd `&lt;`, `&lt;=` DEYİL.</summary>
    [Fact]
    public async Task Approval_On_The_Target_Day_Itself_Is_Still_Allowed()
    {
        var repo = new Repo();
        var submitted = await MakeUc(repo).SubmitAsync(Tenant, Emp, Day, "səbəb yazıram burada");

        var sameDay = new ShiftSwapUseCase(repo,
            new StaticClock(new DateTimeOffset(2026, 3, 5, 7, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified),
            new NoopDispatcher(), new NoopAudit(), new AllowAllPermissions());

        var r = await sameDay.ApproveAsync(Tenant, submitted.Request!.Id, Approver);

        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
    }

    /// <summary>
    /// TAPINTI #30 — <b>«bugün» MAĞAZANIN təqvim günüdür, UTC-nin yox.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> hər iki qapı <c>DateOnly.FromDateTime(now.UtcDateTime)</c>
    /// işlədirdi. Bakı UTC+4-dür: yerli 00:00–04:00 arasında UTC hələ ƏVVƏLKİ gündədir,
    /// yəni hər gecə dörd saat ərzində KEÇMİŞ tarixə sorğu qəbul edilirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Yesterdays_date_is_rejected_in_the_store_calendar_even_when_utc_still_shows_it_as_today()
    {
        var repo = new Repo();

        // Server vaxtı: 5 mart 21:00Z → Bakıda ARTIQ 6 mart 01:00.
        var uc = new ShiftSwapUseCase(repo,
            new StaticClock(new DateTimeOffset(2026, 3, 5, 21, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified),
            new NoopDispatcher(), new NoopAudit(), new AllowAllPermissions(),
            stores: new FixedZone("Asia/Baku"));

        // 5 mart Bakıda artıq KEÇMİŞDİR (yerli bugün 6 mart).
        var r = await uc.SubmitAsync(Tenant, Emp, new DateOnly(2026, 3, 5), "səbəb yazıram burada",
            storeId: Store);

        Assert.Equal(ShiftSwapOutcome.PastDate, r.Outcome);
    }

    /// <summary>Yerli bugünün ÖZÜ hələ qəbul edilir — sərhəd `&lt;`, `&lt;=` deyil.</summary>
    [Fact]
    public async Task The_local_today_itself_is_still_accepted()
    {
        var repo = new Repo();
        var uc = new ShiftSwapUseCase(repo,
            new StaticClock(new DateTimeOffset(2026, 3, 5, 21, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified),
            new NoopDispatcher(), new NoopAudit(), new AllowAllPermissions(),
            stores: new FixedZone("Asia/Baku"));

        var r = await uc.SubmitAsync(Tenant, Emp, new DateOnly(2026, 3, 6), "səbəb yazıram burada",
            storeId: Store);

        Assert.Equal(ShiftSwapOutcome.Ok, r.Outcome);
    }

    /// <summary>Sabit qurşaq qaytaran qoşqu.</summary>
    private sealed class FixedZone : IStoreTimeZoneReader
    {
        private readonly string _tz;
        public FixedZone(string tz) => _tz = tz;
        public Task<string?> GetStoreTimeZoneAsync(TenantScope scope, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<string?>(_tz);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static ShiftSwapUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new ShiftSwapUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit(), new AllowAllPermissions());
    }

    /// <summary>Bu sinifdəki testlər səlahiyyət qapısını yox, aqreqat invariantlarını yoxlayır —
    /// ayrıca «səlahiyyət yoxdur» halı <c>ShiftPlanningUseCaseTests</c>-dədir.</summary>
    private sealed class AllowAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Repo : IShiftSwapRepository
    {
        public ConcurrentDictionary<Guid, ShiftSwapRequest> All { get; } = new();
        public Task<ShiftSwapRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task SaveAsync(ShiftSwapRequest r, CancellationToken ct = default) { All[r.Id] = r; return Task.CompletedTask; }

        // Aşağıdakılar interfeysin sonradan genişləndirilmiş üzvləridir — real
        // in-memory davranışla doldurulub (boş `throw` qoyulmayıb ki, fake gələcək
        // testlərdə də istifadə oluna bilsin).
        public Task<IReadOnlyList<ShiftSwapRequest>> ListPendingAsync(
            Guid tenantId, Guid? storeId = null, CancellationToken ct = default)
        {
            IReadOnlyList<ShiftSwapRequest> rows = All.Values
                .Where(r => r.TenantId == tenantId && r.Status == SwapStatus.PendingApproval)
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<IReadOnlyList<ShiftSwapRequest>> ListForEmployeeAsync(
            Guid tenantId, Guid employeeId, int limit, CancellationToken ct = default)
        {
            IReadOnlyList<ShiftSwapRequest> rows = All.Values
                .Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId)
                .Take(limit)
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<ShiftSwapRequest?> FindOpenForDateAsync(
            Guid tenantId, Guid employeeId, DateOnly targetDate, CancellationToken ct = default)
            => Task.FromResult(All.Values.FirstOrDefault(r =>
                r.TenantId == tenantId &&
                r.EmployeeId == employeeId &&
                r.TargetDate == targetDate &&
                r.Status == SwapStatus.PendingApproval));
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
