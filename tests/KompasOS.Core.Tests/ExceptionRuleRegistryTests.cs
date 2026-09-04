using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Exceptions;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-34 — aşkarlama qaydalarının reyestri.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ExceptionEngineUseCase</c> yalnız «əl ilə istisna yaz», «baxıldı»
/// və «rədd et» metodlarını daşıyırdı — motor AŞKARLAMIRDI, sadəcə başqasının tapdığını
/// qeyd edirdi. Qayda reyestri, icra hesabatı və <c>EXCEPTION_MAX_FINDINGS_PER_RULE</c>
/// həddi ümumiyyətlə yox idi; dörd <c>EXCEPTION_*</c> Root parametri ölü qalırdı.
/// </para>
/// </summary>
public class ExceptionRuleRegistryTests
{
    private sealed record Facts(int Count);

    private sealed class CountingRule : IExceptionRule<Facts>
    {
        public CountingRule(string source, int findings)
        {
            Source = source;
            _findings = findings;
        }

        private readonly int _findings;
        public string Source { get; }
        public string TitleAz => Source;

        public IReadOnlyList<ExceptionFinding> Evaluate(Facts facts) =>
            Enumerable.Range(0, _findings)
                .Select(i => new ExceptionFinding(
                    Guid.NewGuid(), Guid.NewGuid(), $"tapıntı {i}", DedupeKey: $"{Source}:{i}"))
                .ToArray();
    }

    private sealed class ThrowingRule : IExceptionRule<Facts>
    {
        public string Source => "SINIQ_QAYDA";
        public string TitleAz => "Sınıq qayda";
        public IReadOnlyList<ExceptionFinding> Evaluate(Facts facts)
            => throw new InvalidOperationException("qayda daxilində qüsur");
    }

    // ─────────────── qeydiyyat ───────────────

    [Fact]
    public void Rules_are_evaluated_in_registration_order()
    {
        var registry = new ExceptionRuleRegistry<Facts>()
            .Register(new CountingRule("BIRINCI", 1))
            .Register(new CountingRule("IKINCI", 2));

        var (report, _) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 0);

        Assert.Equal(new[] { "BIRINCI", "IKINCI" }, report.Outcomes.Select(o => o.Source));
    }

    /// <summary>
    /// Mənbə kodu dedupe açarının bir hissəsidir — təkrar kod bir qaydanın tapıntılarını
    /// digərinin «təkrarı» kimi udardı.
    /// </summary>
    [Fact]
    public void Duplicate_source_codes_are_rejected()
    {
        var registry = new ExceptionRuleRegistry<Facts>().Register(new CountingRule("EYNI", 1));

        Assert.Throws<InvalidOperationException>(() => registry.Register(new CountingRule("EYNI", 1)));
        Assert.Throws<InvalidOperationException>(() => registry.Register(new CountingRule("eyni", 1)));
    }

    [Fact]
    public void Empty_source_code_is_rejected()
        => Assert.Throws<ArgumentException>(() =>
            new ExceptionRuleRegistry<Facts>().Register(new CountingRule("  ", 1)));

    // ─────────────── hədd ───────────────

    /// <summary>
    /// ƏSAS Y-34 İNVARİANTI: səhv konfiqurasiya edilmiş qayda minlərlə tapıntı verə bilər
    /// (məsələn tolerantlıq 0-a düşəndə HƏR işçi «gecikib» sayılır). Hədssiz motor həmin
    /// gecə inbox-u doldurar və REAL tapıntılar itərdi.
    /// </summary>
    [Fact]
    public void Findings_are_capped_per_rule()
    {
        var registry = new ExceptionRuleRegistry<Facts>().Register(new CountingRule("COX", 500));

        var (report, findings) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 50);

        Assert.Equal(50, findings.Count);
        var outcome = Assert.Single(report.Outcomes);
        Assert.Equal(500, outcome.Found);
        Assert.Equal(50, outcome.Accepted);
        Assert.True(outcome.Truncated);
    }

    /// <summary>Kəsilmə SÜKUTLA baş vermir — hesabatda görünür.</summary>
    [Fact]
    public void Truncation_is_visible_in_the_report()
    {
        var registry = new ExceptionRuleRegistry<Facts>().Register(new CountingRule("COX", 10));

        var (report, _) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 3);

        Assert.True(report.AnyTruncated);
    }

    /// <summary>Hədd 0 = HƏDD YOXDUR (parametr təyin edilməyib), qadağa deyil.</summary>
    [Fact]
    public void Zero_limit_means_unlimited()
    {
        var registry = new ExceptionRuleRegistry<Facts>().Register(new CountingRule("COX", 120));

        var (report, findings) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 0);

        Assert.Equal(120, findings.Count);
        Assert.False(report.AnyTruncated);
    }

    [Fact]
    public void Rule_below_the_limit_is_not_marked_truncated()
    {
        var registry = new ExceptionRuleRegistry<Facts>().Register(new CountingRule("AZ", 3));

        var (report, findings) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 50);

        Assert.Equal(3, findings.Count);
        Assert.False(Assert.Single(report.Outcomes).Truncated);
    }

    // ─────────────── çökmənin izolyasiyası ───────────────

    /// <summary>
    /// Gecə dövrəsində bir qaydanın istisnası bütün aşkarlamanı ləğv etsəydi, tək qüsurlu
    /// qayda sistemi KOR edərdi.
    /// </summary>
    [Fact]
    public void One_failing_rule_does_not_stop_the_others()
    {
        var registry = new ExceptionRuleRegistry<Facts>()
            .Register(new ThrowingRule())
            .Register(new CountingRule("SAGLAM", 4));

        var (report, findings) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 0);

        Assert.Equal(4, findings.Count);
        Assert.Equal(1, report.RulesFailed);
        Assert.False(report.AllFailed);
    }

    /// <summary>Çökmənin SƏBƏBİ hesabatda qalır — «tapıntı yoxdur» ilə qarışmamalıdır.</summary>
    [Fact]
    public void Failure_reason_is_preserved()
    {
        var registry = new ExceptionRuleRegistry<Facts>().Register(new ThrowingRule());

        var (report, _) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 0);

        var outcome = Assert.Single(report.Outcomes);
        Assert.True(outcome.Failed);
        Assert.Contains("qüsur", outcome.FailureMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// BÜTÜN qaydalar çöküb — bu, «tapıntı yoxdur»dan tamamilə fərqli haldır və planlayıcı
    /// onu xəta kimi göstərməlidir.
    /// </summary>
    [Fact]
    public void All_rules_failing_is_distinguishable_from_a_quiet_night()
    {
        var allFailed = new ExceptionRuleRegistry<Facts>().Register(new ThrowingRule());
        var quiet = new ExceptionRuleRegistry<Facts>().Register(new CountingRule("SAKIT", 0));

        Assert.True(allFailed.Evaluate(new Facts(0), 0).Report.AllFailed);
        Assert.False(quiet.Evaluate(new Facts(0), 0).Report.AllFailed);
    }

    [Fact]
    public void Empty_registry_reports_nothing_and_is_not_a_failure()
    {
        var (report, findings) = new ExceptionRuleRegistry<Facts>().Evaluate(new Facts(0), 0);

        Assert.Empty(findings);
        Assert.Equal(0, report.RulesRun);
        Assert.False(report.AllFailed);
    }

    [Fact]
    public void Report_totals_add_up_across_rules()
    {
        var registry = new ExceptionRuleRegistry<Facts>()
            .Register(new CountingRule("A", 2))
            .Register(new CountingRule("B", 3))
            .Register(new ThrowingRule());

        var (report, findings) = registry.Evaluate(new Facts(0), maxFindingsPerRule: 0);

        Assert.Equal(3, report.RulesRun);
        Assert.Equal(5, report.TotalAccepted);
        Assert.Equal(findings.Count, report.TotalAccepted);
    }
}
