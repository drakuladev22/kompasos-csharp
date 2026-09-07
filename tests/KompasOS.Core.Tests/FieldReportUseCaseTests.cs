#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.FieldReports;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.FieldReports;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — <see cref="FieldReportUseCase"/> invariantları:
/// bir aqreqat/iki şablon, foto əlavəsi dedupelidir, close qeyd MƏCBURİ.</summary>
public class FieldReportUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Reporter = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Closer = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Submit_Short_Detail_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.SubmitAsync(Tenant, "AUDIT", "HYGIENE", Store, Reporter, "abc");
        Assert.Equal(FieldReportOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Submit_Creates_Submitted_Report()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.SubmitAsync(Tenant, "AUDIT", "HYGIENE", Store, Reporter, "təsvir uzunluğu");
        Assert.Equal(FieldReportOutcome.Ok, r.Outcome);
        Assert.Equal(FieldReportStatus.Submitted, r.Report!.Status);
    }

    [Fact]
    public async Task AddPhoto_Deduplicates_On_Repeat()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, "AUDIT", "HYGIENE", Store, Reporter, "təsvir uzunluğu");
        await uc.AddPhotoAsync(Tenant, s.Report!.Id, "photo-1");
        var second = await uc.AddPhotoAsync(Tenant, s.Report.Id, "photo-1");
        Assert.Equal(FieldReportOutcome.Ok, second.Outcome);
        Assert.Single(second.Report!.PhotoRefs);
    }

    [Fact]
    public async Task Close_Requires_Terminal_Status_And_Note()
    {
        var uc = MakeUc(new Repo());
        var s = await uc.SubmitAsync(Tenant, "AUDIT", "HYGIENE", Store, Reporter, "təsvir uzunluğu");
        var r = await uc.CloseAsync(Tenant, s.Report!.Id, FieldReportStatus.Resolved, Closer, "ab");
        Assert.Equal(FieldReportOutcome.InvalidState, r.Outcome);

        var ok = await uc.CloseAsync(Tenant, s.Report.Id, FieldReportStatus.Resolved, Closer, "həll etdim burada");
        Assert.Equal(FieldReportOutcome.Ok, ok.Outcome);
        Assert.Equal(FieldReportStatus.Resolved, ok.Report!.Status);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static FieldReportUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new FieldReportUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit(), AlwaysAllowPermissions.Instance);
    }

    private sealed class Repo : IFieldReportRepository
    {
        public ConcurrentDictionary<Guid, FieldReport> All { get; } = new();
        public Task<FieldReport?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task SaveAsync(FieldReport r, CancellationToken ct = default) { All[r.Id] = r; return Task.CompletedTask; }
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
