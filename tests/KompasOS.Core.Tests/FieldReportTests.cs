using System;
using KompasOS.Core.Domain.FieldReports;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — <see cref="FieldReport"/> və <see cref="FieldReportChecklistItem"/> invariantları:
/// bir aqreqat/iki şablon, foto cavab anında məcburidir, AuditScore=null (cavabsız gizlədilmir).</summary>
public class FieldReportTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Reporter = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Closer = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── HESABAT ─────────────────────────── //

    [Fact]
    public void Short_Detail_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => MakeReport(detail: "abc"));
    }

    [Fact]
    public void Report_Type_And_Category_Normalized()
    {
        var r = MakeReport(reportType: "store_audit", category: "hygiene");
        Assert.Equal("STORE_AUDIT", r.ReportType);
        Assert.Equal("HYGIENE", r.Category);
    }

    [Fact]
    public void Terminal_Reconstruction_Requires_Resolver()
    {
        Assert.Throws<InvalidOperationException>(() => new FieldReport(
            Guid.NewGuid(), Tenant, "AUDIT", "HYGIENE", Store, Reporter,
            "kifayət qədər uzun mətn", T0, T0,
            status: FieldReportStatus.Resolved, resolvedBy: Closer, resolvedAt: null,
            resolutionNote: "həll etdim"));
    }

    // ─────────────────────────── FOTO ─────────────────────────── //

    [Fact]
    public void AddPhoto_Deduplicates_Silently()
    {
        var r = MakeReport();
        r.AddPhoto("photo-1", T0.AddHours(1));
        r.AddPhoto("photo-1", T0.AddHours(2));   // təkrar sükutla atılır
        Assert.Single(r.PhotoRefs);
    }

    [Fact]
    public void AddPhoto_Enforces_Max()
    {
        var r = MakeReport();
        for (var i = 0; i < 3; i++) r.AddPhoto($"p-{i}", T0.AddHours(1), maxPhotos: 3);
        Assert.Throws<InvalidOperationException>(() =>
            r.AddPhoto("p-3", T0.AddHours(2), maxPhotos: 3));
    }

    [Fact]
    public void AddPhoto_Rejects_Empty_Ref()
    {
        var r = MakeReport();
        Assert.Throws<InvalidOperationException>(() => r.AddPhoto("  ", T0.AddHours(1)));
    }

    // ─────────────────────────── STATUS MAŞINI ─────────────────────────── //

    [Fact]
    public void StartProgress_Only_From_Submitted()
    {
        var r = MakeReport();
        r.StartProgress(T0.AddHours(1));
        Assert.Equal(FieldReportStatus.InProgress, r.Status);
        Assert.Throws<InvalidOperationException>(() => r.StartProgress(T0.AddHours(2)));
    }

    [Fact]
    public void Close_Requires_Terminal_Status_And_Note()
    {
        var r = MakeReport();
        Assert.Throws<InvalidOperationException>(() =>
            r.Close(FieldReportStatus.Submitted, Closer, "note", T0.AddHours(1)));
        Assert.Throws<InvalidOperationException>(() =>
            r.Close(FieldReportStatus.Resolved, Closer, "ab", T0.AddHours(1)));
    }

    [Fact]
    public void Close_Terminal_Second_Attempt_Blocked()
    {
        var r = MakeReport();
        r.Close(FieldReportStatus.Resolved, Closer, "həll etdim burada", T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() =>
            r.Close(FieldReportStatus.Dismissed, Closer, "yenidən bağlama cəhdi", T0.AddHours(2)));
    }

    // ─────────────────────────── CHECKLIST BƏNDİ ─────────────────────────── //

    [Fact]
    public void ChecklistItem_PositionNo_Cannot_Be_Zero_Or_Negative()
    {
        Assert.Throws<InvalidOperationException>(() => new FieldReportChecklistItem(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), positionNo: 0,
            itemText: "bənd mətni", createdAt: T0, updatedAt: T0));
    }

    [Fact]
    public void ChecklistItem_PhotoRequired_Blocks_Answer_Without_Photo()
    {
        var item = new FieldReportChecklistItem(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), positionNo: 1,
            itemText: "hijyen yoxlanışı", createdAt: T0, updatedAt: T0,
            photoRequired: true);
        Assert.Throws<InvalidOperationException>(() =>
            item.Answer(passed: true, now: T0.AddMinutes(5)));
    }

    [Fact]
    public void ChecklistItem_Answer_With_Photo_Passes()
    {
        var item = new FieldReportChecklistItem(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), positionNo: 1,
            itemText: "hijyen yoxlanışı", createdAt: T0, updatedAt: T0,
            photoRequired: true);
        item.Answer(passed: true, now: T0.AddMinutes(5), photoRef: "https://ev/x.jpg");
        Assert.True(item.Passed);
        Assert.Equal("https://ev/x.jpg", item.PhotoRef);
    }

    [Fact]
    public void IsBlockingFailure_Is_Not_True_When_Not_Answered()
    {
        // migrations/037-dəki qismən indeksin predikatı: passed IS FALSE AND is_blocking.
        var item = new FieldReportChecklistItem(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), positionNo: 1,
            itemText: "yoxlanış", createdAt: T0, updatedAt: T0,
            isBlocking: true);
        Assert.False(item.IsBlockingFailure);   // cavabsız — false
    }

    // ─────────────────────────── AUDIT SCORE ─────────────────────────── //

    [Fact]
    public void AuditScore_Null_When_Nothing_Answered()
    {
        // «0% keçdi» ilə «hələ heç nə yoxlanılmayıb» fərqli hallardır (benchmark qərarı).
        var r = MakeReport();
        Assert.Null(r.AuditScore);
    }

    [Fact]
    public void AuditScore_Percent_Of_Passed_Among_Answered()
    {
        var reportId = Guid.NewGuid();
        var items = new[]
        {
            new FieldReportChecklistItem(Guid.NewGuid(), Tenant, reportId, 1, "yoxa", T0, T0, passed: true),
            new FieldReportChecklistItem(Guid.NewGuid(), Tenant, reportId, 2, "yoxb", T0, T0, passed: false),
        };
        var r = new FieldReport(reportId, Tenant, "AUDIT", "HYGIENE",
            Store, Reporter, "təsvir uzunluğu", T0, T0, items: items);
        Assert.Equal(50.0, r.AuditScore);
    }

    private static FieldReport MakeReport(string reportType = "AUDIT", string category = "HYGIENE",
        string detail = "təsvir uzunluğu") =>
        new(Guid.NewGuid(), Tenant, reportType, category, Store, Reporter, detail, T0, T0);
}
