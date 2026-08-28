using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Performance;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 8 — <see cref="PerformanceReview"/> invariantları:
/// self-review qadağası, dövr formatı, 1-5 KPI, OverallScore düsturu, BƏRPA hesablamır.</summary>
public class PerformanceReviewTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Reviewer = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Reviewer2 = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SelfReview_Blocked_On_Construction()
    {
        Assert.Throws<SelfReviewNotAllowedException>(() => new PerformanceReview(
            Guid.NewGuid(), Tenant, Emp, reviewerId: Emp,
            period: "2026-Q1",
            ratings: new Dictionary<string, int> { { "QUALITY", 4 } },
            notes: null, createdAt: T0, updatedAt: T0));
    }

    [Theory]
    [InlineData("2026")]
    [InlineData("2026-01")]
    [InlineData("2026-12")]
    [InlineData("2026-Q1")]
    [InlineData("2026-Q4")]
    public void Valid_Period_Formats_Accepted(string period)
    {
        var r = new PerformanceReview(Guid.NewGuid(), Tenant, Emp, Reviewer,
            period, new Dictionary<string, int> { { "QUALITY", 4 } }, null, T0, T0);
        Assert.Equal(period, r.Period);
    }

    [Theory]
    [InlineData("26")]
    [InlineData("2026-13")]
    [InlineData("2026-Q5")]
    [InlineData("2026-01-01")]
    [InlineData("QUARTER")]
    public void Invalid_Period_Formats_Rejected(string period)
    {
        Assert.Throws<InvalidOperationException>(() => new PerformanceReview(
            Guid.NewGuid(), Tenant, Emp, Reviewer, period,
            new Dictionary<string, int> { { "QUALITY", 4 } }, null, T0, T0));
    }

    [Fact]
    public void Empty_Ratings_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new PerformanceReview(
            Guid.NewGuid(), Tenant, Emp, Reviewer, "2026-Q1",
            new Dictionary<string, int>(), null, T0, T0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Out_Of_Range_Scores_Rejected(int score)
    {
        Assert.Throws<InvalidOperationException>(() => new PerformanceReview(
            Guid.NewGuid(), Tenant, Emp, Reviewer, "2026-Q1",
            new Dictionary<string, int> { { "QUALITY", score } }, null, T0, T0));
    }

    [Fact]
    public void OverallScore_Formula_1_To_100_Scale()
    {
        // 1 bal → 0; 3 bal → 50; 5 bal → 100.
        var r1 = Make(new Dictionary<string, int> { { "A", 1 } });
        Assert.Equal(0m, r1.OverallScore);

        var r3 = Make(new Dictionary<string, int> { { "A", 3 } });
        Assert.Equal(50m, r3.OverallScore);

        var r5 = Make(new Dictionary<string, int> { { "A", 5 } });
        Assert.Equal(100m, r5.OverallScore);
    }

    [Fact]
    public void OverallScore_Averages_Equal_Weights()
    {
        // 3 və 5 orta 4 → (4-1)/4 * 100 = 75.
        var r = Make(new Dictionary<string, int> { { "A", 3 }, { "B", 5 } });
        Assert.Equal(75m, r.OverallScore);
    }

    [Fact]
    public void KPI_Codes_Are_Normalized_To_UpperInvariant()
    {
        var r = Make(new Dictionary<string, int> { { "quality", 4 } });
        Assert.True(r.Ratings.ContainsKey("QUALITY"));
    }

    [Fact]
    public void Reconstruction_Preserves_Provided_OverallScore()
    {
        // BƏRPA yolunda köhnə düstur qorunur — Root sonradan düsturu dəyişsə də.
        var r = new PerformanceReview(Guid.NewGuid(), Tenant, Emp, Reviewer, "2026-Q1",
            new Dictionary<string, int> { { "QUALITY", 4 } }, null, T0, T0,
            overallScore: 42.42m);
        Assert.Equal(42.42m, r.OverallScore);   // yenidən hesablanmır
    }

    // ─────────────────────────── UPDATE ─────────────────────────── //

    [Fact]
    public void UpdateRatings_SelfReview_Blocked()
    {
        var r = Make(new Dictionary<string, int> { { "A", 3 } });
        Assert.Throws<SelfReviewNotAllowedException>(() =>
            r.UpdateRatings(Emp, new Dictionary<string, int> { { "A", 4 } }, null, T0.AddHours(1)));
    }

    [Fact]
    public void UpdateRatings_Can_Change_Reviewer_And_Score()
    {
        var r = Make(new Dictionary<string, int> { { "A", 3 } });
        r.UpdateRatings(Reviewer2, new Dictionary<string, int> { { "A", 5 } }, "yeni qeyd", T0.AddHours(1));
        Assert.Equal(Reviewer2, r.ReviewerId);
        Assert.Equal(100m, r.OverallScore);
        Assert.Equal("yeni qeyd", r.Notes);
    }

    private static PerformanceReview Make(Dictionary<string, int> ratings) =>
        new(Guid.NewGuid(), Tenant, Emp, Reviewer, "2026-Q1", ratings, null, T0, T0);
}
