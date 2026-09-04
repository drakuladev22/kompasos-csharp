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
        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default) { All[r.Id] = r; return Task.CompletedTask; }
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
