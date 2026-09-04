using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Domain.FaceControl;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı möhləti və «qeydiyyat aparılmayıb» qaydası.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>FACE_ENROLLMENT_GRACE_DAYS</c> Root açarı <c>SystemLimitKey</c> və
/// <c>DefaultLimits</c>-dən başqa HEÇ BİR yerdə oxunmurdu; qeydiyyatın APARILMADIĞI faktı
/// isə heç bir ekranda görünmürdü. Nəticədə üz qapısı qeydiyyatsız işçi üçün əbədi açıq
/// qalırdı və bunu kimsə görmürdü.
/// </para>
/// </summary>
public class FaceEnrollmentPolicyTests
{
    private static readonly DateOnly Today = new(2026, 9, 4);

    // ─────────────── möhlət ───────────────

    [Fact]
    public void Deadline_is_hire_date_plus_grace_days()
    {
        var grace = FaceEnrollmentPolicy.GraceFor(7, new DateOnly(2026, 9, 1), Today);

        Assert.Equal(new DateOnly(2026, 9, 8), grace.Deadline);
        Assert.Equal(4, grace.DaysLeft);
        Assert.False(grace.IsOverdue);
    }

    /// <summary>Son tarixin ÖZÜ hələ gecikmə deyil — «8 sentyabradək» 8 sentyabrı əhatə edir.</summary>
    [Fact]
    public void The_deadline_day_itself_is_not_yet_overdue()
    {
        var onDeadline = FaceEnrollmentPolicy.GraceFor(7, new DateOnly(2026, 8, 28), Today);
        var dayAfter = FaceEnrollmentPolicy.GraceFor(7, new DateOnly(2026, 8, 27), Today);

        Assert.Equal(0, onDeadline.DaysLeft);
        Assert.False(onDeadline.IsOverdue);
        Assert.True(dayAfter.IsOverdue);
    }

    /// <summary>
    /// İşə qəbul tarixi bilinmirsə möhlət HESABLANMIR — uydurma başlanğıc nöqtəsi ekranda
    /// YALAN bir son tarix göstərərdi.
    /// </summary>
    [Fact]
    public void Unknown_hire_date_yields_no_deadline_and_is_not_overdue()
    {
        var grace = FaceEnrollmentPolicy.GraceFor(7, null, Today);

        Assert.Null(grace.Deadline);
        Assert.False(grace.IsOverdue);
    }

    /// <summary>
    /// Möhlət 0/mənfi olanda qayda SÖNÜR, hamını gecikmiş SAYMIR — Root-un yazı səhvi
    /// bütün heyəti bir gecədə siyahıya doldurmamalıdır.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Non_positive_grace_disables_the_deadline(int graceDays)
    {
        var grace = FaceEnrollmentPolicy.GraceFor(graceDays, new DateOnly(2020, 1, 1), Today);

        Assert.Null(grace.Deadline);
        Assert.False(grace.IsOverdue);
        Assert.Equal(0, grace.GraceDays);
    }

    [Fact]
    public void Overdue_cutoff_walks_back_by_the_grace_period()
        => Assert.Equal(new DateOnly(2026, 8, 28), FaceEnrollmentPolicy.OverdueCutoff(7, Today));

    // ─────────────── qayda ───────────────

    [Fact]
    public void Rule_flags_only_employees_past_the_grace_period()
    {
        var overdue = new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "Gecikmiş", new DateOnly(2026, 8, 1));
        var withinGrace = new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "Təzə", new DateOnly(2026, 9, 2));
        var unknownHire = new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "Tarixsiz", null);

        var findings = new OverdueFaceEnrollmentRule().Evaluate(
            new OverdueFaceEnrollmentFacts(Today, 7, new[] { overdue, withinGrace, unknownHire }));

        var single = Assert.Single(findings);
        Assert.Equal(overdue.EmployeeId, single.EmployeeId);
        Assert.Contains("34 gündür işdədir", single.Detail, StringComparison.Ordinal);
        Assert.Contains("möhlət: 7 gün", single.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// Dedupe açarı «işçi + gün»dür: problem HƏLL OLUNANA qədər hər gecə bir dəfə görünür.
    /// Tək açar (yalnız işçi) seçilsəydi istisna BİR dəfə yaranar və nəzərdən keçirildikdən
    /// sonra susardı — halbuki qeydiyyat hələ də aparılmayıb.
    /// </summary>
    [Fact]
    public void Dedupe_key_includes_the_day_so_it_reappears_every_night()
    {
        var person = new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "Gecikmiş", new DateOnly(2026, 8, 1));
        var rule = new OverdueFaceEnrollmentRule();

        var today = rule.Evaluate(new OverdueFaceEnrollmentFacts(Today, 7, new[] { person }));
        var tomorrow = rule.Evaluate(new OverdueFaceEnrollmentFacts(Today.AddDays(1), 7, new[] { person }));

        Assert.Equal($"{person.EmployeeId}:2026-09-04", today[0].DedupeKey);
        Assert.NotEqual(today[0].DedupeKey, tomorrow[0].DedupeKey);
    }

    /// <summary>Möhlət mənasızdırsa qayda BOŞ siyahı verir — hamını istisnaya salmır.</summary>
    [Fact]
    public void Zero_grace_produces_no_findings_at_all()
    {
        var people = Enumerable.Range(0, 50)
            .Select(_ => new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "X", new DateOnly(2010, 1, 1)))
            .ToArray();

        var findings = new OverdueFaceEnrollmentRule().Evaluate(
            new OverdueFaceEnrollmentFacts(Today, 0, people));

        Assert.Empty(findings);
    }

    /// <summary>Kontekst araşdırma üçün struktur qalır — mətndən geri parse edilmir.</summary>
    [Fact]
    public void Finding_carries_structured_context()
    {
        var person = new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "Gecikmiş", new DateOnly(2026, 8, 1));

        var finding = new OverdueFaceEnrollmentRule().Evaluate(
            new OverdueFaceEnrollmentFacts(Today, 7, new[] { person }))[0];

        Assert.NotNull(finding.Context);
        Assert.Equal("2026-08-01", finding.Context!["hire_date"]);
        Assert.Equal(34, finding.Context["waiting_days"]);
        Assert.Equal(7, finding.Context["grace_days"]);
    }

    /// <summary>
    /// Qayda reyestrə düşəndə mənbə kodu SABİT qalmalıdır — dedupe açarı ona bağlıdır,
    /// dəyişdirmək köhnə sətirləri «yetim» edər.
    /// </summary>
    [Fact]
    public void Source_code_is_stable_and_registrable()
    {
        var rule = new OverdueFaceEnrollmentRule();
        Assert.Equal("FACE_ENROLLMENT_OVERDUE", rule.Source);

        var registry = new ExceptionRuleRegistry<OverdueFaceEnrollmentFacts>().Register(rule);
        Assert.Single(registry.Rules);
        Assert.Throws<InvalidOperationException>(() => registry.Register(new OverdueFaceEnrollmentRule()));
    }

    /// <summary>
    /// Hədd tapıntıları ATMIR — icranı kəsir və kəsilməni hesabatda GÖRÜNƏN edir.
    /// İlk gecə bütün heyət siyahıya düşə bilər və bu, səhv deyil.
    /// </summary>
    [Fact]
    public void First_run_may_flag_everyone_but_the_cap_makes_truncation_visible()
    {
        var people = Enumerable.Range(0, 40)
            .Select(_ => new UnenrolledEmployee(Guid.NewGuid(), Guid.NewGuid(), "X", new DateOnly(2020, 1, 1)))
            .ToArray();
        var registry = new ExceptionRuleRegistry<OverdueFaceEnrollmentFacts>()
            .Register(new OverdueFaceEnrollmentRule());

        var (report, findings) = registry.Evaluate(
            new OverdueFaceEnrollmentFacts(Today, 7, people), maxFindingsPerRule: 10);

        Assert.Equal(10, findings.Count);
        Assert.True(report.AnyTruncated);
        Assert.Equal(40, report.Outcomes[0].Found);
    }
}
