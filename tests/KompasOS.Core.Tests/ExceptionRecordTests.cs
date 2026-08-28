using System;
using KompasOS.Core.Domain.Exceptions;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — <see cref="ExceptionRecord"/> Vahid İstisna Motoru invariantları:
/// avtomatik cəriməyə çevrilməzlik, terminal keçidlər, dismiss qeyd tələb edir, reviewed etmir.</summary>
public class ExceptionRecordTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Reviewer = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Short_Source_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new ExceptionRecord(
            Guid.NewGuid(), Tenant, source: "XA", employeeId: Emp, storeId: Store,
            detail: "istisna izahı", createdAt: T0));
    }

    [Fact]
    public void Short_Detail_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new ExceptionRecord(
            Guid.NewGuid(), Tenant, "ANOMALY", Emp, Store, detail: "ab", createdAt: T0));
    }

    [Fact]
    public void Source_Is_Normalized_To_UpperInvariant()
    {
        var e = Make(source: "behavior_anomaly");
        Assert.Equal("BEHAVIOR_ANOMALY", e.Source);
    }

    [Fact]
    public void Fresh_Open_Record_Emits_Raised_Event()
    {
        var e = Make();
        Assert.True(e.IsOpen);
        Assert.IsType<ExceptionRaisedEvent>(Assert.Single(e.CollectEvents()));
    }

    [Fact]
    public void Reconstruction_Inactive_Requires_Reviewer_And_Time()
    {
        Assert.Throws<InvalidOperationException>(() => new ExceptionRecord(
            Guid.NewGuid(), Tenant, "ANOMALY", Emp, Store, "istisna izahı", T0,
            status: ExceptionStatus.Dismissed, reviewedBy: Reviewer, reviewedAt: null,
            reviewNote: "səbəb var"));
    }

    // ─────────────────────────── MARK REVIEWED ─────────────────────────── //

    [Fact]
    public void MarkReviewed_Does_Not_Require_Note()
    {
        var e = Make();
        e.MarkReviewed(Reviewer, T0.AddHours(1));
        Assert.Equal(ExceptionStatus.Reviewed, e.Status);
        Assert.Null(e.ReviewNote);
    }

    [Fact]
    public void MarkReviewed_With_Short_Note_Rejected()
    {
        // Qeyd yazılıbsa min uzunluğa tabedir — "ok" doldurulmuş görsənir amma heç nə izah etmir.
        var e = Make();
        Assert.Throws<InvalidOperationException>(() =>
            e.MarkReviewed(Reviewer, T0.AddHours(1), note: "ok"));
    }

    [Fact]
    public void MarkReviewed_Terminal_Second_Attempt_Blocked()
    {
        var e = Make();
        e.MarkReviewed(Reviewer, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => e.MarkReviewed(Reviewer, T0.AddHours(2)));
        Assert.Throws<InvalidOperationException>(() =>
            e.Dismiss(Reviewer, T0.AddHours(2), "əsassız idi bu"));
    }

    // ─────────────────────────── DISMISS ─────────────────────────── //

    [Fact]
    public void Dismiss_Requires_Note()
    {
        var e = Make();
        Assert.Throws<InvalidOperationException>(() =>
            e.Dismiss(Reviewer, T0.AddHours(1), note: ""));
        Assert.Throws<InvalidOperationException>(() =>
            e.Dismiss(Reviewer, T0.AddHours(1), note: "qısa"));
    }

    [Fact]
    public void Dismiss_Emits_ReviewDecided_Event()
    {
        var e = Make();
        e.CollectEvents();
        e.Dismiss(Reviewer, T0.AddHours(1), "əsassız gec avtobus idi");
        var evt = Assert.IsType<ExceptionReviewDecidedEvent>(Assert.Single(e.CollectEvents()));
        Assert.Equal(ExceptionStatus.Dismissed, evt.Status);
        Assert.Equal(Reviewer, evt.DecidedBy);
    }

    // ─────────────────────────── AGE ─────────────────────────── //

    [Fact]
    public void AgeHours_Reports_Elapsed_Time()
    {
        var e = Make();
        Assert.Equal(24.0, e.AgeHours(T0.AddHours(24)), precision: 2);
    }

    private static ExceptionRecord Make(string source = "ANOMALY") =>
        new(Guid.NewGuid(), Tenant, source, Emp, Store, "istisna izahı", T0);
}
