using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Exports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>kompas1.md Faza 8 — ExportPreflight qaydaları.</summary>
public class ExportPreflightUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly Guid Store = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Target = new(2026, 5, 15);

    [Fact]
    public async Task Denies_Without_Manage_Corrections_Permission()
    {
        var uc = Build(allow: false, out _, out _);
        var r = await uc.RecordCorrectionAsync(Tenant, Actor, Emp, Target, "worked_days",
            "5", "6", "səbəb yazıram düzəliş üçün");
        Assert.Equal(ExportCorrectionOutcome.Denied, r.Outcome);
    }

    [Fact]
    public async Task Rejects_Short_Reason()
    {
        var uc = Build(allow: true, out _, out _);
        var r = await uc.RecordCorrectionAsync(Tenant, Actor, Emp, Target, "worked_days",
            "5", "6", "qısa");
        Assert.Equal(ExportCorrectionOutcome.ReasonTooShort, r.Outcome);
    }

    [Fact]
    public async Task Records_Correction_And_Audits()
    {
        var uc = Build(allow: true, out var repo, out var audit);
        var r = await uc.RecordCorrectionAsync(Tenant, Actor, Emp, Target, "worked_days",
            "5", "6", "kamera nasazlığı düzəldilib");
        Assert.Equal(ExportCorrectionOutcome.Ok, r.Outcome);
        Assert.NotNull(r.Correction);
        Assert.Single(repo.Saved);
        Assert.Contains(audit.Written, w => w.Action.StartsWith("EXPORT_CORRECTION_RECORDED"));
    }

    [Fact]
    public void Previous_Range_Is_Same_Length_And_One_Day_Before_Start()
    {
        var (start, end) = ExportPreflightUseCase.PreviousRange(new DateOnly(2026, 4, 1), 15);
        Assert.Equal(new DateOnly(2026, 3, 17), start);
        Assert.Equal(new DateOnly(2026, 3, 31), end);
        Assert.Equal(15, (end.DayNumber - start.DayNumber) + 1);
    }

    [Fact]
    public void Filter_By_Role_Returns_All_When_Code_Empty()
    {
        var rows = new[]
        {
            new ExportRowFacts(Emp, Store, "SELLER", 0, 30, true),
            new ExportRowFacts(Guid.NewGuid(), Store, "MANAGER", 0, 30, true),
        };
        Assert.Equal(2, ExportPreflightUseCase.FilterByRole(rows, null).Count);
        Assert.Equal(2, ExportPreflightUseCase.FilterByRole(rows, "").Count);
    }

    [Fact]
    public void Filter_By_Role_Uses_Code_Not_Name_And_Is_Case_Insensitive()
    {
        var rows = new[]
        {
            new ExportRowFacts(Emp, Store, "SELLER", 0, 30, true),
            new ExportRowFacts(Guid.NewGuid(), Store, "MANAGER", 0, 30, true),
        };
        var filtered = ExportPreflightUseCase.FilterByRole(rows, "seller");
        Assert.Single(filtered);
    }

    [Fact]
    public void Validate_Flags_Store_When_Absence_Ratio_Exceeds_Threshold()
    {
        var rows = new[]
        {
            new ExportRowFacts(Emp, Store, "SELLER", 20, 10, true),
            new ExportRowFacts(Guid.NewGuid(), Store, "SELLER", 15, 15, true),
            new ExportRowFacts(Guid.NewGuid(), Store, "SELLER", 18, 12, true),
        };
        var findings = ExportPreflightUseCase.Validate(rows, rangeDayCount: 30,
            new ExportValidationThresholds(StoreAbsencePct: 0.30m, StoreMinEmployees: 3));
        Assert.Contains(findings, f => f.Code == "STORE_ABSENCE_ANOMALY");
    }

    [Fact]
    public void Validate_Skips_Store_Below_Min_Employees()
    {
        var rows = new[] { new ExportRowFacts(Emp, Store, "SELLER", 25, 5, true) };
        var findings = ExportPreflightUseCase.Validate(rows, rangeDayCount: 30,
            new ExportValidationThresholds(StoreAbsencePct: 0.30m, StoreMinEmployees: 3));
        Assert.DoesNotContain(findings, f => f.Code == "STORE_ABSENCE_ANOMALY");
    }

    [Fact]
    public void Validate_Flags_Individual_Absence_Above_Range()
    {
        var rows = new[] { new ExportRowFacts(Emp, Store, "SELLER", 40, 0, true) };
        var findings = ExportPreflightUseCase.Validate(rows, rangeDayCount: 30, new ExportValidationThresholds());
        Assert.Contains(findings, f => f.Code == "ABSENCE_EXCEEDS_RANGE");
    }

    [Fact]
    public void MetricDelta_Formats_With_Typographic_Minus_And_Handles_Missing_Baseline()
    {
        Assert.Equal("+3", new MetricDelta("k", "l", 5, 2).DeltaTextAz());
        Assert.Equal("−2", new MetricDelta("k", "l", 3, 5).DeltaTextAz());
        Assert.Equal("0", new MetricDelta("k", "l", 3, 3).DeltaTextAz());
        Assert.Equal("—", new MetricDelta("k", "l", 3, 0, HasBaseline: false).DeltaTextAz());
    }

    private ExportPreflightUseCase Build(bool allow, out StubRepo repo, out StubAudit audit)
    {
        repo = new StubRepo();
        audit = new StubAudit();
        return new ExportPreflightUseCase(repo, audit, new StubClock(T0), new StubPerms(allow));
    }

    private sealed class StubRepo : IExportCorrectionRepository
    {
        public List<ExportCorrection> Saved { get; } = new();
        public Task SaveAsync(ExportCorrection e, CancellationToken ct = default)
        { Saved.Add(e); return Task.CompletedTask; }
        public Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(Guid t, string type, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ExportCorrection>>(Saved.Where(c => c.TargetDate >= s && c.TargetDate <= e).ToArray());
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        public StubClock(DateTimeOffset t) => _t = t;
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, TimeTrustLevel.ServerVerified));
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<(string Action, Guid? Subject)> Written { get; } = new();
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default)
        { Written.Add((a, s)); return Task.CompletedTask; }
    }

    private sealed class StubPerms : IPermissionService
    {
        private readonly bool _allow;
        public StubPerms(bool a) => _allow = a;
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }
}
