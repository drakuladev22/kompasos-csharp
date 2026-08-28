using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC Faza 6 #14 — üç əmək qanunu qaydası (istirahət, məcburi fasilə, ardıcıl gün).
/// Bütün qaydalar YALNIZ XƏBƏRDARLIQdır — heç biri istisna atmır.
/// </summary>
public class LaborComplianceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Employee = Guid.NewGuid();
    private static readonly LaborLimits Standard = new(
        MinRestHours: 12,
        MandatoryBreakMinutes: 30,
        BreakRequiredAfterHours: 6,
        MaxConsecutiveWorkDays: 6);

    [Fact]
    public void MinRest_Violated_When_Previous_Night_Shift_Overlaps()
    {
        var day = new DateOnly(2026, 4, 10);
        var previous = new PlannedShift(day.AddDays(-1), false,
            new ShiftSchedule(new TimeOnly(22, 0), new TimeOnly(6, 0)));   // gecə növbəsi 22-06
        var target = new PlannedShift(day, false,
            new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(18, 0)));

        var findings = LaborRuleEvaluator.Evaluate(target, new[] { previous }, Standard);

        Assert.Contains(findings, f => f.Kind == LaborRuleKind.MinRest && f.RelatedDate == previous.ShiftDate);
    }

    [Fact]
    public void MinRest_Zero_Hours_Rule_Silent()
    {
        var day = new DateOnly(2026, 4, 10);
        var previous = new PlannedShift(day.AddDays(-1), false,
            new ShiftSchedule(new TimeOnly(22, 0), new TimeOnly(6, 0)));
        var target = new PlannedShift(day, false,
            new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(18, 0)));
        var mute = Standard with { MinRestHours = 0 };

        var findings = LaborRuleEvaluator.Evaluate(target, new[] { previous }, mute);

        Assert.DoesNotContain(findings, f => f.Kind == LaborRuleKind.MinRest);
    }

    [Fact]
    public void MandatoryBreak_Triggered_When_Shift_Exceeds_Threshold()
    {
        var day = new DateOnly(2026, 4, 10);
        var target = new PlannedShift(day, false,
            new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(20, 0)));   // 11 saat

        var findings = LaborRuleEvaluator.Evaluate(target, Array.Empty<PlannedShift>(), Standard);

        Assert.Contains(findings, f => f.Kind == LaborRuleKind.MandatoryBreak);
    }

    [Fact]
    public void MaxConsecutiveDays_Off_Day_Never_Warns()
    {
        var day = new DateOnly(2026, 4, 10);
        var window = Enumerable.Range(-6, 6)
            .Select(offset => new PlannedShift(day.AddDays(offset), false,
                new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(18, 0))))
            .ToList();
        var target = new PlannedShift(day, IsOffDay: true, Schedule: null);

        var findings = LaborRuleEvaluator.Evaluate(target, window, Standard);

        Assert.DoesNotContain(findings, f => f.Kind == LaborRuleKind.MaxConsecutiveDays);
    }

    [Fact]
    public void MaxConsecutiveDays_Warns_When_Streak_Exceeds()
    {
        var day = new DateOnly(2026, 4, 10);
        // hədd 6-dır — cəmi 7 gün ardıcıl (target daxil)
        var window = Enumerable.Range(-6, 6)
            .Select(offset => new PlannedShift(day.AddDays(offset), false,
                new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(15, 0))))
            .ToList();
        var target = new PlannedShift(day, false,
            new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(15, 0)));

        var findings = LaborRuleEvaluator.Evaluate(target, window, Standard);

        Assert.Contains(findings, f => f.Kind == LaborRuleKind.MaxConsecutiveDays);
    }

    [Fact]
    public void Sanitize_Clamps_Negative_To_Zero()
    {
        var l = LaborLimits.Sanitize(-5, -1, -2, -3);
        Assert.Equal(0, l.MinRestHours);
        Assert.Equal(0, l.MandatoryBreakMinutes);
        Assert.Equal(0, l.BreakRequiredAfterHours);
        Assert.Equal(0, l.MaxConsecutiveWorkDays);
    }

    [Fact]
    public async Task UseCase_Filters_Foreign_Employees_From_Window()
    {
        var day = new DateOnly(2026, 4, 10);
        var reader = new FakeShifts(new[]
        {
            new StoredShift(Guid.NewGuid(), day.AddDays(-1), false,
                new ShiftSchedule(new TimeOnly(22, 0), new TimeOnly(6, 0))),   // başqası
            new StoredShift(Employee, day.AddDays(-1), false,
                new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(17, 0))),   // öz
        });
        var uc = new LaborComplianceUseCase(reader, new StaticLimits(Standard));
        var findings = await uc.ReviewAsync(Tenant, Employee, day, isOffDay: false,
            schedule: new ShiftSchedule(new TimeOnly(9, 0), new TimeOnly(17, 0)));

        // Yalnız öz növbəsi ilə hesab: 17:00 → sonrakı gün 09:00 = 16 saat istirahət → yaşıl.
        Assert.DoesNotContain(findings, f => f.Kind == LaborRuleKind.MinRest);
    }

    // ─────────────── köməkçilər ───────────────
    private sealed class FakeShifts : ILaborShiftReader
    {
        private readonly IReadOnlyList<StoredShift> _all;
        public FakeShifts(IReadOnlyList<StoredShift> all) { _all = all; }
        public Task<IReadOnlyList<StoredShift>> ListRangeAsync(
            Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StoredShift>>(_all);
    }
    private sealed class StaticLimits : ILaborLimitsProvider
    {
        private readonly LaborLimits _l;
        public StaticLimits(LaborLimits l) { _l = l; }
        public Task<LaborLimits> LoadAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_l);
    }
}
