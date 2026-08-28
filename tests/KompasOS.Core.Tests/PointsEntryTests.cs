using System;
using KompasOS.Core.Domain.SalesPoints;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 6 — <see cref="PointsEntry"/> invariantları:
/// müsbət xal, MatchConfidence UNASSIGNED qadağası, 72-saatlıq etiraz pəncərəsi,
/// Correct/Reverse status keçidləri, M-6 EXPIRED etiraz qərara bağlana bilir.</summary>
public class PointsEntryTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Admin = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── YARADILIŞ ─────────────────────────── //

    [Fact]
    public void Points_Must_Be_Positive()
    {
        Assert.Throws<InvalidPointsException>(() => new PointsEntry(
            Guid.NewGuid(), Tenant, Emp, Store, points: 0, T0));
        Assert.Throws<InvalidPointsException>(() => new PointsEntry(
            Guid.NewGuid(), Tenant, Emp, Store, points: -5, T0));
    }

    [Fact]
    public void Unassigned_Confidence_Cannot_Create_Entry()
    {
        Assert.Throws<InvalidOperationException>(() => new PointsEntry(
            Guid.NewGuid(), Tenant, Emp, Store, points: 10, T0,
            confidence: MatchConfidence.Unassigned));
    }

    [Fact]
    public void LowConfidence_Awards_Points_Immediately()
    {
        // Bölmə 6: nəzərdən keçirmə növbəsi insan sürətindədir; xal dərhal verilir.
        var e = new PointsEntry(Guid.NewGuid(), Tenant, Emp, Store, points: 10, T0,
            confidence: MatchConfidence.LowConfidenceMatch);
        Assert.Equal(PointsEntryStatus.Active, e.Status);
        Assert.Equal(10, e.EffectivePoints);
    }

    [Fact]
    public void OriginalPoints_Never_Change_Even_After_Correct()
    {
        var e = Make(15);
        e.Correct(newPoints: 5, Admin, T0.AddHours(1), "səhv hesablanıb bu");
        Assert.Equal(15, e.OriginalPoints);   // dəyişmir
        Assert.Equal(5, e.Points);
    }

    // ─────────────────────────── ETİRAZ PƏNCƏRƏSİ ─────────────────────────── //

    [Fact]
    public void DisputeWindow_Closes_After_72h()
    {
        var e = Make(10);
        Assert.True(e.IsDisputeWindowOpen(T0.AddHours(71)));
        Assert.False(e.IsDisputeWindowOpen(T0.AddHours(72)));
    }

    [Fact]
    public void OpenDispute_Blocked_When_Window_Closed()
    {
        var e = Make(10);
        Assert.Throws<InvalidOperationException>(() =>
            e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(73)));
    }

    [Fact]
    public void OpenDispute_Rejects_Short_Reason()
    {
        var e = Make(10);
        Assert.Throws<InvalidOperationException>(() =>
            e.OpenDispute("qısa", T0.AddHours(1)));
    }

    [Fact]
    public void Second_Dispute_Blocked_While_First_Pending()
    {
        var e = Make(10);
        e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() =>
            e.OpenDispute("başqa səbəb yenidən", T0.AddHours(2)));
    }

    [Fact]
    public void Pending_Dispute_Does_Not_Reduce_Effective_Points()
    {
        // Cərimədəki eyni prinsip: qərardan əvvəl işçini cəzalandırma.
        var e = Make(10);
        e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(1));
        Assert.Equal(10, e.EffectivePoints);
    }

    // ─────────────────────────── EXPIRE (M-6) ─────────────────────────── //

    [Fact]
    public void ExpireDispute_Does_Nothing_While_Window_Open()
    {
        var e = Make(10);
        e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(1));
        Assert.False(e.ExpireDispute(T0.AddHours(2)));
        Assert.Equal(PointsAppealStatus.Pending, e.AppealStatus);
    }

    [Fact]
    public void ExpireDispute_Marks_Expired_But_Keeps_Undecided()
    {
        var e = Make(10);
        e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(1));
        Assert.True(e.ExpireDispute(T0.AddHours(73)));
        Assert.Equal(PointsAppealStatus.Expired, e.AppealStatus);
        Assert.True(e.HasUndecidedDispute);   // M-6: qərar hələ mümkündür
        Assert.False(PointsAppealStatus.Expired.IsDecided());
    }

    [Fact]
    public void Expired_Dispute_Can_Still_Be_Resolved_By_Correct()
    {
        // M-6 struktur qazanc: gec gələn qərar ledger və etiraz sətrini yekunlaşdırır.
        var e = Make(10);
        e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(1));
        e.ExpireDispute(T0.AddHours(73));

        e.Correct(newPoints: 5, Admin, T0.AddHours(100), "gec baxdıq düzəldirik");
        Assert.Equal(PointsEntryStatus.Corrected, e.Status);
        Assert.Equal(PointsAppealStatus.Approved, e.AppealStatus);   // etiraz yekunlaşdı
    }

    [Fact]
    public void Expired_Dispute_Can_Be_Rejected_M6()
    {
        var e = Make(10);
        e.OpenDispute("səbəb ən azı on simvol", T0.AddHours(1));
        e.ExpireDispute(T0.AddHours(73));

        e.RejectDispute(Admin, T0.AddHours(100), "əsassız etiraz idi bu");
        Assert.Equal(PointsAppealStatus.Rejected, e.AppealStatus);
    }

    // ─────────────────────────── CORRECT / REVERSE ─────────────────────────── //

    [Fact]
    public void Correct_Zero_Redirects_To_Reverse()
    {
        var e = Make(10);
        Assert.Throws<InvalidOperationException>(() =>
            e.Correct(newPoints: 0, Admin, T0.AddHours(1), "səhv burada var"));
    }

    [Fact]
    public void Reverse_Zeros_Effective_But_Keeps_Points_For_Audit()
    {
        var e = Make(10);
        e.Reverse(Admin, T0.AddHours(1), "tam ləğv burada olur");
        Assert.Equal(PointsEntryStatus.Reversed, e.Status);
        Assert.Equal(0, e.EffectivePoints);
        Assert.Equal(10, e.Points);   // Points DƏYİŞMİR — audit üçün
    }

    [Fact]
    public void Second_Correct_Or_Reverse_Blocked()
    {
        var e = Make(10);
        e.Correct(5, Admin, T0.AddHours(1), "birinci düzəliş var");
        Assert.Throws<InvalidOperationException>(() =>
            e.Correct(3, Admin, T0.AddHours(2), "ikinci düzəliş cəhdi"));
        Assert.Throws<InvalidOperationException>(() =>
            e.Reverse(Admin, T0.AddHours(2), "artıq düzəldilmiş sətri ləğv edə bilmərik"));
    }

    [Fact]
    public void RejectDispute_Blocked_When_No_Dispute()
    {
        var e = Make(10);
        Assert.Throws<InvalidOperationException>(() =>
            e.RejectDispute(Admin, T0.AddHours(1), "səbəb ən azı on simvol"));
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static PointsEntry Make(int points) =>
        new(Guid.NewGuid(), Tenant, Emp, Store, points, T0);
}
