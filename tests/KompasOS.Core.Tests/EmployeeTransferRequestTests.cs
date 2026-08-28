using System;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 3.3 — <see cref="EmployeeTransferRequest"/> invariantları:
/// eyni mağaza qadağası, vəzifə ayrılığı, geri çəkmə DEADLOCK həllidir.</summary>
public class EmployeeTransferRequestTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid From = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid To = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Hr = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Same_Store_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new EmployeeTransferRequest(
            Guid.NewGuid(), Tenant, Emp, From, From, "səbəb var", Emp, T0));
    }

    [Fact]
    public void Short_Reason_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new EmployeeTransferRequest(
            Guid.NewGuid(), Tenant, Emp, From, To, "abc", Emp, T0));
    }

    [Fact]
    public void Fresh_Request_Is_Pending_And_Emits_Event()
    {
        var r = Make();
        Assert.Equal(TransferStatus.PendingApproval, r.Status);
        Assert.IsType<TransferRequestedEvent>(Assert.Single(r.CollectEvents()));
    }

    [Fact]
    public void Employee_Cannot_Decide_Own_Request()
    {
        var r = Make();
        Assert.Throws<InvalidOperationException>(() => r.Approve(Emp, T0.AddHours(1)));
        Assert.Throws<InvalidOperationException>(() =>
            r.Reject(Emp, T0.AddHours(1), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void Reject_Requires_MinDecisionReason()
    {
        var r = Make();
        Assert.Throws<InvalidOperationException>(() =>
            r.Reject(Hr, T0.AddHours(1), "qısa"));
    }

    [Fact]
    public void Approve_Sets_Approved_And_Decided_By_HR()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1));
        Assert.Equal(TransferStatus.Approved, r.Status);
        Assert.Equal(Hr, r.DecidedBy);
        Assert.False(r.IsWithdrawn);   // HR təsdiqi, geri çəkmə yox
    }

    [Fact]
    public void Second_Decision_Blocked()
    {
        var r = Make();
        r.Approve(Hr, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => r.Approve(Hr, T0.AddHours(2)));
        Assert.Throws<InvalidOperationException>(() =>
            r.Reject(Hr, T0.AddHours(2), "yenidən rədd etmə səbəbi"));
    }

    // ─────────────────────────── GERİ ÇƏKMƏ (DEADLOCK HƏLLİ) ─────────────────────────── //

    [Fact]
    public void Withdraw_Marks_Rejected_With_Requester_As_Decider()
    {
        // Sxem tərəfindəki `chk_transfer_decision` — decided_by MƏCBURİDİR.
        // Withdraw REJECTED-ə keçir amma decided_by = requester.
        var r = Make();
        r.Withdraw(T0.AddHours(1));
        Assert.Equal(TransferStatus.Rejected, r.Status);
        Assert.Equal(Emp, r.DecidedBy);   // sorğuçunun özü
        Assert.True(r.IsWithdrawn);   // ekran «işçi geri çəkdi» göstərəcək
    }

    [Fact]
    public void Withdraw_Uses_Custom_Reason_When_Provided()
    {
        var r = Make();
        r.Withdraw(T0.AddHours(1), reason: "  köçürməkdən vaz keçdim  ");
        Assert.Equal("köçürməkdən vaz keçdim", r.DecisionReason);
    }

    [Fact]
    public void Withdraw_Blocked_After_Decision()
    {
        // Sonuncu təsdiqçi itsə də sorğu ƏBƏDİ açıq QALMIR — amma qərardan sonra geri çəkmə yoxdur.
        var r = Make();
        r.Approve(Hr, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => r.Withdraw(T0.AddHours(2)));
    }

    [Fact]
    public void HR_Reject_Is_Not_Marked_As_Withdrawn()
    {
        // «HR rədd etdi» və «işçi geri çəkdi» fərqi.
        var r = Make();
        r.Reject(Hr, T0.AddHours(1), "uyğun deyil buna");
        Assert.False(r.IsWithdrawn);
    }

    private static EmployeeTransferRequest Make() =>
        new(Guid.NewGuid(), Tenant, Emp, From, To,
            reason: "başqa filiala keçmək", requestedBy: Emp, createdAt: T0);
}
