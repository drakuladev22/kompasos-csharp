using System;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 4, 6 — <see cref="Fine"/> aqreqatının kritik invariantları:
/// dəyişməzlik qaydası, 72-saat pəncərəsi, 4-şərtli export kilidi.
/// <para>
/// Bu testlər aqreqatı UseCase-ə bağlamazdan ƏVVƏL harness kimi çıxış edir —
/// yeni FineIssuanceUseCase / FineReviewUseCase əlavə edildikdə vəziyyət maşını
/// artıq testlərlə qorunur.
/// </para>
/// </summary>
public class FineAggregateTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Op = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid FineType = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Leave = new("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── ISSUE ─────────────────────────── //

    [Fact]
    public void Manual_Requires_FineType_Photo_And_Operator()
    {
        // Manual mənbə üç sahə tələb edir (anti-fraud, bölmə 4).
        Assert.Throws<DomainRuleException>(() => Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.ManualCamera,
            new Money(10m), T0, fineTypeId: null, photoEvidenceUrl: "x", issuedBy: Op));
        Assert.Throws<DomainRuleException>(() => Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.ManualCamera,
            new Money(10m), T0, fineTypeId: FineType, photoEvidenceUrl: null, issuedBy: Op));
        Assert.Throws<DomainRuleException>(() => Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.ManualCamera,
            new Money(10m), T0, fineTypeId: FineType, photoEvidenceUrl: "x", issuedBy: null));
    }

    [Fact]
    public void AutoDelay_Requires_LeaveRequest()
    {
        Assert.Throws<DomainRuleException>(() => Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.AutoDelay,
            new Money(10m), T0, leaveRequestId: null));
    }

    [Fact]
    public void Issue_Rejects_Negative_Amount()
    {
        Assert.Throws<DomainRuleException>(() => Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.AutoDelay,
            new Money(-1m), T0, leaveRequestId: Leave));
    }

    [Fact]
    public void Fresh_Fine_Is_PendingReview_And_Not_Visible_To_Employee()
    {
        var fine = MakeAuto(new Money(50m));
        Assert.Equal(FineStatus.PendingReview, fine.Status);
        Assert.False(fine.IsVisibleToEmployee);            // iki mərhələli görünmə (M-3)
        Assert.False(fine.IsExportable(T0));               // hələ nəşr olunmayıb
    }

    // ─────────────────────────── PUBLISH / APPEAL WINDOW ─────────────────────────── //

    [Fact]
    public void Publish_Opens_72h_Window_From_PublishedAt_Not_IssuedAt()
    {
        // KRİTİK: sayğac published_at-dan başlayır (bölmə 4). İşarə etmək — SPEC.
        var fine = MakeAuto(new Money(50m));
        var publishedAt = T0.AddDays(5);                   // 5 gün gec nəşr
        fine.Publish(Op, publishedAt);

        Assert.Equal(FineStatus.Published, fine.Status);
        Assert.Equal(publishedAt.AddHours(Fine.DefaultAppealWindowHours), fine.AppealWindowClosesAt);
        Assert.True(fine.IsAppealWindowOpen(publishedAt.AddHours(71)));
        Assert.False(fine.IsAppealWindowOpen(publishedAt.AddHours(72)));
    }

    [Fact]
    public void Publish_Uses_Tenant_Provided_Window_When_Passed()
    {
        var fine = MakeAuto(new Money(50m));
        fine.Publish(Op, T0, appealWindowHours: 48);
        Assert.Equal(48, fine.AppealWindowHours);
        Assert.Equal(T0.AddHours(48), fine.AppealWindowClosesAt);
    }

    [Fact]
    public void Publish_Rejects_NonPositive_Window()
    {
        var fine = MakeAuto(new Money(50m));
        Assert.Throws<DomainRuleException>(() => fine.Publish(Op, T0, appealWindowHours: 0));
    }

    [Fact]
    public void Publish_Only_From_PendingReview()
    {
        var fine = MakeAuto(new Money(50m));
        fine.Publish(Op, T0);
        Assert.Throws<DomainRuleException>(() => fine.Publish(Op, T0));   // ikinci dəfə
    }

    // ─────────────────────────── EXPORT LOCK (4 ŞƏRT) ─────────────────────────── //

    [Fact]
    public void Exportable_Requires_All_Four_Conditions()
    {
        var fine = MakeAuto(new Money(50m));
        fine.Publish(Op, T0);

        // (b) etiraz pəncərəsi bağlanana qədər export QADAĞAN
        Assert.False(fine.IsExportable(T0.AddHours(71)));
        Assert.True(fine.IsExportable(T0.AddHours(72)));

        // (d) qərarsız etiraz varsa — qadağan (M-6, dördüncü şərt)
        fine.MarkAppealOpened();
        Assert.False(fine.IsExportable(T0.AddHours(200)));
        fine.MarkAppealDecided();
        Assert.True(fine.IsExportable(T0.AddHours(200)));

        // (c) bir dəfə export olduqdan sonra təkrar QADAĞAN
        fine.MarkExported("2026-03", T0.AddHours(200));
        Assert.False(fine.IsExportable(T0.AddHours(300)));
    }

    [Fact]
    public void PendingReview_Is_Never_Exportable()
    {
        var fine = MakeAuto(new Money(50m));
        Assert.False(fine.IsExportable(T0.AddYears(1)));
    }

    // ─────────────────────────── REVIEW DISCARD ─────────────────────────── //

    [Fact]
    public void DiscardInReview_Only_Before_Publish_And_Requires_Reason()
    {
        var fine = MakeAuto(new Money(50m));
        Assert.Throws<DomainRuleException>(() => fine.DiscardInReview(Op, T0, "qısa"));
        fine.DiscardInReview(Op, T0, "səbəb minimum on simvol");
        Assert.Equal(FineStatus.Reversed, fine.Status);
        Assert.Equal(Money.Zero, fine.Amount);

        // ikinci discard qadağan
        Assert.Throws<DomainRuleException>(() => fine.DiscardInReview(Op, T0, "yenidən səbəb yazıram"));
    }

    // ─────────────────────────── REVERSE (POST-PUBLISH) ─────────────────────────── //

    [Fact]
    public void Reverse_FullCancel_Zeros_Amount_But_Keeps_Original()
    {
        var fine = MakeAuto(new Money(50m));
        fine.Publish(Op, T0);
        fine.Reverse(Op, T0.AddHours(10), "etiraz qəbul edildi ondan uzun");

        Assert.Equal(FineStatus.Reversed, fine.Status);
        Assert.Equal(Money.Zero, fine.Amount);
        Assert.Equal(new Money(50m), fine.OriginalAmount);   // dəyişməzlik qaydası
    }

    [Fact]
    public void Reverse_Reduced_Requires_Smaller_Positive_Amount()
    {
        var fine = MakeAuto(new Money(100m));
        fine.Publish(Op, T0);

        // ≥ orijinaldan böyük dəyər qadağan
        Assert.Throws<DomainRuleException>(() => fine.Reverse(
            Op, T0.AddHours(10), "səbəb kifayət qədər uzun",
            newAmount: new Money(100m)));
        // mənfi dəyər qadağan (D-R2-01)
        Assert.Throws<DomainRuleException>(() => fine.Reverse(
            Op, T0.AddHours(10), "səbəb kifayət qədər uzun",
            newAmount: new Money(-1m)));

        fine.Reverse(Op, T0.AddHours(10), "səbəb kifayət qədər uzun", newAmount: new Money(30m));
        Assert.Equal(FineStatus.Reduced, fine.Status);
        Assert.Equal(new Money(30m), fine.Amount);
        Assert.Equal(new Money(100m), fine.OriginalAmount);
    }

    [Fact]
    public void Reverse_Only_From_Published()
    {
        var fine = MakeAuto(new Money(50m));
        Assert.Throws<DomainRuleException>(() => fine.Reverse(Op, T0, "səbəb kifayət qədər uzun"));
    }

    [Fact]
    public void Reverse_Requires_MinLength_Reason()
    {
        var fine = MakeAuto(new Money(50m));
        fine.Publish(Op, T0);
        Assert.Throws<DomainRuleException>(() => fine.Reverse(Op, T0.AddHours(1), "qısa"));
    }

    // ─────────────────────────── PAYROLL CORRECTION FLAG ─────────────────────────── //

    [Fact]
    public void RequiresPayrollCorrection_Only_After_Export_And_Reversal()
    {
        var fine = MakeAuto(new Money(100m));
        fine.Publish(Op, T0);

        Assert.False(fine.RequiresPayrollCorrection);
        fine.MarkExported("2026-03", T0.AddHours(72));
        Assert.False(fine.RequiresPayrollCorrection);   // hələ ləğv olmayıb

        fine.Reverse(Op, T0.AddHours(100), "post-export etiraz qəbul edildi");
        Assert.True(fine.RequiresPayrollCorrection);    // M-6 tələbi
    }

    // ─────────────────────────── ARDINCA EVENT ─────────────────────────── //

    [Fact]
    public void Issue_Records_FineIssuedEvent()
    {
        var fine = MakeAuto(new Money(25m));
        var events = fine.CollectEvents();
        var issued = Assert.IsType<FineIssuedEvent>(Assert.Single(events));
        Assert.Equal(new Money(25m), issued.Amount);
        Assert.Equal(Emp, issued.EmployeeId);
    }

    [Fact]
    public void Reverse_Records_FineReversedEvent()
    {
        var fine = MakeAuto(new Money(25m));
        fine.Publish(Op, T0);
        fine.CollectEvents();  // yaradılış hadisəsini boşalt

        fine.Reverse(Op, T0.AddHours(10), "etiraz qəbul olundu bu uzundur", newAmount: null);
        var evt = Assert.IsType<FineReversedEvent>(Assert.Single(fine.CollectEvents()));
        Assert.Equal(Money.Zero, evt.NewAmount);
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static Fine MakeAuto(Money amount) => Fine.Issue(
        Guid.NewGuid(), Tenant, Emp, Store, FineSource.AutoDelay,
        amount, T0, leaveRequestId: Leave);
}
