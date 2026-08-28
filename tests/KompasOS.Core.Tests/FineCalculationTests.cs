using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — Cərimə düsturunun testi (DB-dən oxunan qayda + aylıq maaş).</summary>
public class FineCalculationTests
{
    private static readonly Guid Emp = new("cccccccc-cccc-cccc-cccc-cccccccccccc");

    [Fact]
    public async Task Amount_Is_PercentOfSalary_Rounded2()
    {
        var uc = new FineCalculationUseCase(
            new StaticRule(new FineRule("LATE_10", PercentOfSalary: 5m, DeductFromBonus: false)),
            new StaticSalary(1230.50m),
            new NoopAudit());

        var r = await uc.CalculateAsync(Emp, "LATE_10");
        Assert.Equal(new Money(61.53m), r.Amount);   // 1230.50 * 5% = 61.525 → 61.53 (AwayFromZero)
        Assert.False(r.DeductFromBonus);
    }

    [Fact]
    public async Task DeductFromBonus_PropagatedFromRule()
    {
        var uc = new FineCalculationUseCase(
            new StaticRule(new FineRule("MISS_FACE", PercentOfSalary: 2m, DeductFromBonus: true)),
            new StaticSalary(2000m),
            new NoopAudit());
        var r = await uc.CalculateAsync(Emp, "MISS_FACE");
        Assert.Equal(new Money(40m), r.Amount);
        Assert.True(r.DeductFromBonus);
    }

    [Fact]
    public async Task UnknownFineType_Throws()
    {
        var uc = new FineCalculationUseCase(new EmptyRuleStore(), new StaticSalary(1000m), new NoopAudit());
        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.CalculateAsync(Emp, "NOPE"));
    }

    private sealed class StaticRule : IFineRuleStore
    {
        private readonly FineRule _r;
        public StaticRule(FineRule r) => _r = r;
        public Task<FineRule?> GetAsync(string c, CancellationToken ct = default) => Task.FromResult<FineRule?>(_r);
    }
    private sealed class EmptyRuleStore : IFineRuleStore { public Task<FineRule?> GetAsync(string c, CancellationToken ct = default) => Task.FromResult<FineRule?>(null); }
    private sealed class StaticSalary : IEmployeeSalaryStore
    {
        private readonly Money _v;
        public StaticSalary(decimal v) => _v = new Money(v);
        public Task<Money> GetMonthlyAsync(Guid e, CancellationToken ct = default) => Task.FromResult(_v);
    }
    private sealed class NoopAudit : IAuditLog { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
