using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Cərimə hesablanması.
/// Düstur SPEC-in <c>fine_types</c> cədvəlindəki dəqiq faiz + kəsintiməntiqinə əsaslanır.
/// Bu use-case DB-dən oxunan qaydaya əməl edir, kod içində düstur hardcode etmir (SPEC "İCAD ETMƏ").
/// </summary>
public sealed class FineCalculationUseCase
{
    private readonly IFineRuleStore _rules;
    private readonly IEmployeeSalaryStore _salaries;
    private readonly IAuditLog _audit;

    public FineCalculationUseCase(IFineRuleStore rules, IEmployeeSalaryStore salaries, IAuditLog audit)
    {
        _rules = rules;
        _salaries = salaries;
        _audit = audit;
    }

    /// <summary>
    /// Verilmiş cərimə növü + işçi üçün hesablama.
    /// <see cref="FineRule.PercentOfSalary"/> aylıq maaşa vurulur; nəticə
    /// <see cref="FineRule.DeductFromBonus"/> true olduqda "bonus balı-dan çıxarılacaq" kimi işarələnir (Dual-Track).
    /// <para>
    /// Nəticə <see cref="Money"/> value object-idir — DB NUMERIC(10,2) limiti və
    /// AwayFromZero yuvarlaqlaşdırması <see cref="Money"/>-nin daxilində zorla saxlanılır.
    /// </para>
    /// </summary>
    public async Task<FineCalculationResult> CalculateAsync(Guid employeeId, string fineTypeCode, CancellationToken ct = default)
    {
        var rule = await _rules.GetAsync(fineTypeCode, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Naməlum cərimə növü: {fineTypeCode}");
        // Money-nın `*` operatoru daxildə AwayFromZero-ya yuvarlaqlaşdırır və MaxAmount-u yoxlayır —
        // Math.Round + limit yoxlaması kod içində TƏKRAR OLUNMUR (VO tərəfindən mərkəzləşdirilib).
        var monthlySalary = await _salaries.GetMonthlyAsync(employeeId, ct).ConfigureAwait(false);
        var amount = monthlySalary * (rule.PercentOfSalary / 100m);

        await _audit.WriteAsync($"fine.calculated:{fineTypeCode}", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new FineCalculationResult(amount, rule.DeductFromBonus);
    }
}

public sealed record FineRule(string Code, decimal PercentOfSalary, bool DeductFromBonus);
public sealed record FineCalculationResult(Money Amount, bool DeductFromBonus);

public interface IFineRuleStore
{
    Task<FineRule?> GetAsync(string code, CancellationToken cancellationToken = default);
}

public interface IEmployeeSalaryStore
{
    /// <summary>İşçinin aylıq maaşı — <see cref="Money"/> value object. Impl DB-dən oxuyanda
    /// limit/rounding invariantları konstruktorda avtomatik tətbiq olunur.</summary>
    Task<Money> GetMonthlyAsync(Guid employeeId, CancellationToken cancellationToken = default);
}
