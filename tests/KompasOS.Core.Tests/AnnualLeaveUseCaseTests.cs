#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 4 — <see cref="AnnualLeaveUseCase"/> invariantları:
/// üst-üstə düşən təsdiqlənmiş məzuniyyət bloklanır, balans şərti UPDATE ilə yarışa qapı,
/// balans kifayət etmirsə heç bir sətir dəyişmir, ləğvdə balans qaytarılır.</summary>
public class AnnualLeaveUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Hr = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateOnly Start = new(2026, 4, 1);
    private static readonly DateOnly End = new(2026, 4, 10);
    private static readonly DateOnly Today = new(2026, 3, 20);
    private static readonly DateTimeOffset T0 = new(2026, 3, 15, 8, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── SUBMIT ─────────────────────────── //

    /// <summary>
    /// TAPINTI #8 — <b>eyni sorğunu iki dəfə təsdiqləmək balansı iki dəfə silirdi.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> qərar yolu «oxu → yaddaşda <c>EnsureDecidable</c> → balansı sil →
    /// <c>SaveAsync</c>» idi; <c>SaveAsync</c> isə şərtsiz upsert-dir. İki paralel təsdiq
    /// eyni sorğunu «PendingApproval» görüb hər ikisi balansdan gün silirdi — balansın öz
    /// şərti UPDATE-i yalnız «mənfiyə düşməsin»i qoruyur, «eyni sorğu iki dəfə»ni yox.
    /// Bu testdə repo qoşqusu real DB-nin predikatlı UPDATE-ini modelləşdirir.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_second_approval_of_the_same_request_does_not_consume_the_balance_twice()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);

        var first = await uc.ApproveAsync(Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);
        Assert.Equal(AnnualLeaveOutcome.Ok, first.Outcome);
        var consumedAfterFirst = repo.Consumed;

        // İkinci qərar — DB-də sətir artıq PendingApproval DEYİL.
        var second = await uc.ApproveAsync(Tenant, submitted.Request.Id, Hr, deductedDays: 7m);

        Assert.NotEqual(AnnualLeaveOutcome.Ok, second.Outcome);
        Assert.Equal(consumedAfterFirst, repo.Consumed);   // balans İKİNCİ dəfə silinmir
    }

    [Fact]
    public async Task Submit_Overlap_Blocked()
    {
        var repo = new Repo();
        var existing = new AnnualLeaveRequest(Guid.NewGuid(), Tenant, Emp, Start, End, T0);
        existing.Approve(Hr, T0.AddHours(1), 7m);
        repo.All[existing.Id] = existing;
        repo.SetOverlap(existing);

        var uc = MakeUc(repo);
        var r = await uc.SubmitAsync(Tenant, Emp, Start, End);
        Assert.Equal(AnnualLeaveOutcome.OverlapsApproved, r.Outcome);
    }

    [Fact]
    public async Task Submit_Invalid_Range_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.SubmitAsync(Tenant, Emp, End, Start);   // end < start
        Assert.Equal(AnnualLeaveOutcome.InvalidRange, r.Outcome);
    }

    [Fact]
    public async Task Submit_Success_Creates_Pending_Request()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var r = await uc.SubmitAsync(Tenant, Emp, Start, End);
        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Equal(AnnualLeaveStatus.PendingApproval, r.Request!.Status);
        Assert.Single(repo.All);
    }

    /// <summary>
    /// Canlı QA (2026-09-28, qa.satici): eyni tarixlər iki dəfə göndərildi və ikisi də HR
    /// növbəsinə düşdü. İkincisi artıq yaradılmır, əvəzində gözləyən sorğu qaytarılır.
    /// </summary>
    [Fact]
    public async Task The_same_dates_cannot_be_requested_twice_while_the_first_waits()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var first = await uc.SubmitAsync(Tenant, Emp, Start, End);

        var again = await uc.SubmitAsync(Tenant, Emp, Start, End);

        Assert.Equal(AnnualLeaveOutcome.OverlapsPending, again.Outcome);
        Assert.Equal(first.Request!.Id, again.Request!.Id);
        Assert.Single(repo.All);
    }

    /// <summary>Kəsişən, amma fərqli aralıq da rədd olunur — iki təsdiq eyni günləri iki dəfə silərdi.</summary>
    [Fact]
    public async Task An_overlapping_range_is_refused_while_the_first_waits()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        await uc.SubmitAsync(Tenant, Emp, Start, End);

        var overlapping = await uc.SubmitAsync(Tenant, Emp, End, End.AddDays(3));
        var separate = await uc.SubmitAsync(Tenant, Emp, End.AddDays(1), End.AddDays(3));

        Assert.Equal(AnnualLeaveOutcome.OverlapsPending, overlapping.Outcome);
        Assert.Equal(AnnualLeaveOutcome.Ok, separate.Outcome);
        Assert.Equal(2, repo.All.Count);
    }

    /// <summary>Rədd edilmiş sorğu yeni sorğunun qarşısını KƏSMİR — yalnız gözləyən kəsir.</summary>
    [Fact]
    public async Task A_rejected_request_does_not_block_a_new_one()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var first = await uc.SubmitAsync(Tenant, Emp, Start, End);
        first.Request!.Reject(Hr, T0.AddHours(1), "tarixlər uyğun deyil");

        var again = await uc.SubmitAsync(Tenant, Emp, Start, End);

        Assert.Equal(AnnualLeaveOutcome.Ok, again.Outcome);
    }

    // ─────────────────────────── APPROVE + BALANS ─────────────────────────── //

    [Fact]
    public async Task Approve_Self_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        var r = await uc.ApproveAsync(Tenant, submitted.Request!.Id, Emp, deductedDays: 7m);
        Assert.Equal(AnnualLeaveOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Approve_Insufficient_Balance_Does_Not_Mutate_Aggregate()
    {
        var repo = new Repo();
        repo.BalanceAvailable = false;   // şərti UPDATE FAİL
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        var r = await uc.ApproveAsync(Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);

        Assert.Equal(AnnualLeaveOutcome.InsufficientBalance, r.Outcome);
        // Aqreqat mutasiya olmadı: status Pending qaldı.
        Assert.Equal(AnnualLeaveStatus.PendingApproval, r.Request!.Status);
    }

    [Fact]
    public async Task Approve_Success_Consumes_Balance_And_Freezes_DeductedDays()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        var r = await uc.ApproveAsync(Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);

        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Equal(AnnualLeaveStatus.Approved, r.Request!.Status);
        Assert.Equal(7m, r.Request.DeductedDays);
        Assert.Equal(7m, repo.Consumed);
    }

    [Fact]
    public async Task ApproveAsSickLeave_Sets_Zero_DeductedDays_HR5()
    {
        // HR-5: xəstəlik icazəsi balansdan gün ÇIXMIR.
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        var r = await uc.ApproveAsSickLeaveAsync(
            Tenant, submitted.Request!.Id, Hr, "B-2024/117");

        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.True(r.Request!.IsSickLeave);
        Assert.Equal(0m, r.Request.DeductedDays);
        Assert.Equal(0m, repo.Consumed);   // balansdan çıxmadı
    }

    // ─────────────────────────── REJECT ─────────────────────────── //

    [Fact]
    public async Task Reject_Records_Reason_And_Does_Not_Consume_Balance()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        var r = await uc.RejectAsync(Tenant, submitted.Request!.Id, Hr, "uyğun tarixlər deyil bu");

        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Equal(AnnualLeaveStatus.Rejected, r.Request!.Status);
        Assert.Equal(0m, repo.Consumed);
    }

    // ─────────────────────────── CANCEL ─────────────────────────── //

    [Fact]
    public async Task CancelApproved_Restores_Frozen_Days_To_Balance()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        await uc.ApproveAsync(Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);

        var r = await uc.CancelApprovedAsync(
            Tenant, submitted.Request.Id, Hr, "işçi vaz keçdi burada", today: Today);
        Assert.Equal(AnnualLeaveOutcome.Ok, r.Outcome);
        Assert.Equal(AnnualLeaveStatus.Rejected, r.Request!.Status);
        Assert.True(r.Request.IsCancelled);
        Assert.Equal(7m, repo.Restored);
    }

    [Fact]
    public async Task CancelApproved_On_Started_Leave_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var submitted = await uc.SubmitAsync(Tenant, Emp, Start, End);
        await uc.ApproveAsync(Tenant, submitted.Request!.Id, Hr, deductedDays: 7m);

        var r = await uc.CancelApprovedAsync(
            Tenant, submitted.Request.Id, Hr, "vaz keçdi ondan uzun",
            today: Start);   // start_date <= today
        Assert.Equal(AnnualLeaveOutcome.InvalidState, r.Outcome);
        Assert.Equal(0m, repo.Restored);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    // ─────────── filialsız (şəbəkə səviyyəli) işçinin məzuniyyəti ───────────
    //
    // NƏ SINMIŞDI. `SubmitAsync` işçinin filialını `StoreScope.Assert`-ə verirdi, o isə
    // `Guid.Empty`-də QƏSDƏN `ArgumentException` atır («store_id doldurulmalıdır»).
    // CEO, HR və Admin heç bir filiala bağlı DEYİL — yəni bu rollar öz məzuniyyətini
    // ümumiyyətlə istəyə bilmirdi. Sahibin qərarı (2026-09-22): «məzuniyyəti HR
    // təsdiqləməlidir» — sorğu verilə bilməlidir, qərar onsuz da HR-dadır.

    [Fact]
    public async Task An_employee_without_a_store_can_request_leave()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var tenant = TenantScope.ForTests(Tenant);

        var r = await uc.SubmitAsync(
            StoreScope.AllStores(tenant), Guid.Empty, Tenant, Emp, Start, End);

        Assert.NotEqual(AnnualLeaveOutcome.NotFound, r.Outcome);
        Assert.Single(repo.All);
    }

    /// <summary>
    /// QAPI ZƏİFLƏMİR: mağazaya bağlı rol şəbəkə səviyyəli işçinin sorğusuna toxuna bilməz.
    /// Fail-closed davranış dəyişmir — yalnız istisnanın SƏBƏBİ düzəlir.
    /// </summary>
    [Fact]
    public async Task A_store_bound_actor_cannot_submit_for_an_employee_without_a_store()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var tenant = TenantScope.ForTests(Tenant);
        var oneStore = StoreScope.SingleStore(tenant, Guid.Parse("dddddddd-0000-0000-0000-000000000001"));

        await Assert.ThrowsAsync<StoreScopeViolationException>(
            () => uc.SubmitAsync(oneStore, Guid.Empty, Tenant, Emp, Start, End));

        Assert.Empty(repo.All);
    }

    private static AnnualLeaveUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new AnnualLeaveUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit(),
            TestAnnualLeave.Service(repo));
    }

    private sealed class Repo : IAnnualLeaveRepository
    {
        public ConcurrentDictionary<Guid, AnnualLeaveRequest> All { get; } = new();
        public bool BalanceAvailable { get; set; } = true;
        public decimal Consumed { get; private set; }
        public decimal Restored { get; private set; }
        private AnnualLeaveRequest? _overlap;
        public void SetOverlap(AnnualLeaveRequest overlap) => _overlap = overlap;

        public Task<AnnualLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default) =>
            Task.FromResult(_overlap);
        public Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default) =>
            Task.FromResult(System.Linq.Enumerable.FirstOrDefault(All.Values, r =>
                r.EmployeeId == e && r.Status == AnnualLeaveStatus.PendingApproval && r.StartDate <= en && s <= r.EndDate));
        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default) { All[r.Id] = r; return Task.CompletedTask; }
        /// <summary>
        /// Şərti keçid — REAL repo-nun predikatlı UPDATE-i ilə eyni davranış: bir sorğu
        /// YALNIZ BİR DƏFƏ qərar ala bilir. Sadəcə `true` qaytarmaq testləri paralel
        /// təsdiq yarışına qarşı KOR edərdi.
        /// <para>
        /// Yaddaşdakı aqreqat çağırandan ƏVVƏL mutasiya olunduğu üçün statusu ondan oxumaq
        /// olmur (obyekt eynidir) — ona görə qərar alınmış id-lər ayrıca saxlanılır.
        /// </para>
        /// </summary>
        public HashSet<Guid> DecidedIds { get; } = new();

        public Task<bool> TryMarkDecidedAsync(
            Guid t, AnnualLeaveRequest r, AnnualLeaveStatus expected, CancellationToken ct = default)
        {
            if (!DecidedIds.Add(r.Id)) return Task.FromResult(false);
            All[r.Id] = r;
            return Task.FromResult(true);
        }

        public Task<bool> ConsumeBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        {
            if (!BalanceAvailable) return Task.FromResult(false);
            Consumed += d;
            return Task.FromResult(true);
        }
        public Task RestoreBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
        {
            Restored += d;
            return Task.CompletedTask;
        }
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
