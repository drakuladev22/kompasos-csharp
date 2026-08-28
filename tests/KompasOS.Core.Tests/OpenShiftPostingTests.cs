using System;
using KompasOS.Core.Domain.OpenShifts;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 6 — <see cref="OpenShiftPosting"/> invariantları:
/// yalnız Open-dan Claim; self-claim qadağası; OP-4 Release; avtomatik Expire; Cancel terminaldır.</summary>
public class OpenShiftPostingTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Mode = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Poster = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Emp = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Emp2 = new("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Admin = new("77777777-7777-7777-7777-777777777777");
    private static readonly DateOnly TomorrowDate = new(2026, 3, 2);
    private static readonly DateOnly YesterdayDate = new(2026, 2, 28);
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private static OpenShiftSlot Slot => new(Store, TomorrowDate, Mode);

    // ─────────────────────────── YARADILIŞ ─────────────────────────── //

    [Fact]
    public void Fresh_Posting_Is_Open_And_Emits_Posted_Event()
    {
        var p = Make();
        Assert.Equal(OpenShiftStatus.Open, p.Status);
        Assert.True(p.IsOpen);
        Assert.IsType<OpenShiftPostedEvent>(Assert.Single(p.CollectEvents()));
    }

    // ─────────────────────────── CLAIM ─────────────────────────── //

    [Fact]
    public void Claim_Only_From_Open_State()
    {
        var p = Make();
        p.Claim(Emp, T0.AddMinutes(5));
        Assert.Throws<InvalidOperationException>(() => p.Claim(Emp2, T0.AddMinutes(6)));
    }

    [Fact]
    public void Poster_Cannot_Claim_Own_Posting()
    {
        // Vəzifə ayrılığı: elanı açan onu özü tuta bilməz.
        var p = Make();
        Assert.Throws<InvalidOperationException>(() => p.Claim(Poster, T0.AddMinutes(5)));
    }

    [Fact]
    public void Claim_Transitions_To_Claimed_And_Emits_Event()
    {
        var p = Make();
        p.CollectEvents();
        p.Claim(Emp, T0.AddMinutes(5));
        Assert.Equal(OpenShiftStatus.Claimed, p.Status);
        Assert.Equal(Emp, p.ClaimedBy);
        Assert.IsType<OpenShiftClaimedEvent>(Assert.Single(p.CollectEvents()));
    }

    // ─────────────────────────── RELEASE (OP-4) ─────────────────────────── //

    [Fact]
    public void Release_Only_From_Claimed()
    {
        var p = Make();
        Assert.Throws<InvalidOperationException>(() =>
            p.Release(Emp, T0.AddMinutes(10), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void Release_Requires_MinReason()
    {
        var p = Make();
        p.Claim(Emp, T0.AddMinutes(5));
        Assert.Throws<InvalidOperationException>(() =>
            p.Release(Emp, T0.AddMinutes(10), "qısa"));
    }

    [Fact]
    public void Release_Returns_To_Open_And_Clears_Claim_Fields()
    {
        var p = Make();
        p.Claim(Emp, T0.AddMinutes(5));
        p.Release(Emp, T0.AddMinutes(10), "xəstələndim gedə bilmirəm");

        Assert.Equal(OpenShiftStatus.Open, p.Status);
        Assert.Null(p.ClaimedBy);   // invariant: OPEN-də tutma sahələri NULL
        Assert.Null(p.ClaimedAt);
        // Release-dən sonra başqa işçi tuta bilməlidir.
        p.Claim(Emp2, T0.AddMinutes(15));
        Assert.Equal(Emp2, p.ClaimedBy);
    }

    // ─────────────────────────── EXPIRE (planlaşdırılmış) ─────────────────────────── //

    [Fact]
    public void Expire_Does_Nothing_When_Not_Open()
    {
        var p = Make();
        p.Claim(Emp, T0.AddMinutes(5));
        Assert.False(p.Expire(T0.AddDays(5)));
    }

    [Fact]
    public void Expire_Does_Nothing_When_ShiftDate_In_Future_Or_Today()
    {
        var p = Make();   // ShiftDate = TomorrowDate
        Assert.False(p.Expire(T0));

        // Bugün üçün slot — səhər hələ tutula bilər.
        var today = DateOnly.FromDateTime(T0.UtcDateTime);
        var todaySlot = new OpenShiftSlot(Store, today, Mode);
        var pToday = new OpenShiftPosting(Guid.NewGuid(), Tenant, todaySlot, Poster, T0);
        Assert.False(pToday.Expire(T0));
    }

    [Fact]
    public void Expire_Cancels_Past_Open_Posting_Without_Actor()
    {
        var pastSlot = new OpenShiftSlot(Store, YesterdayDate, Mode);
        var p = new OpenShiftPosting(Guid.NewGuid(), Tenant, pastSlot, Poster, T0.AddDays(-2));

        Assert.True(p.Expire(T0));
        Assert.Equal(OpenShiftStatus.Cancelled, p.Status);
        Assert.Null(p.CancelledBy);   // qərarı insan vermir
        Assert.Equal(OpenShiftPosting.ExpiredCancelReason, p.CancelReason);

        // İdempotent — dəyişmir.
        Assert.False(p.Expire(T0.AddHours(1)));
    }

    // ─────────────────────────── CANCEL (admin qərarı) ─────────────────────────── //

    [Fact]
    public void Cancel_Only_From_Open_State()
    {
        var p = Make();
        p.Claim(Emp, T0.AddMinutes(5));
        Assert.Throws<InvalidOperationException>(() =>
            p.Cancel(Admin, T0.AddMinutes(10), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void Cancel_Requires_MinReason_And_Is_Terminal()
    {
        var p = Make();
        Assert.Throws<InvalidOperationException>(() =>
            p.Cancel(Admin, T0.AddMinutes(5), "qısa"));

        p.Cancel(Admin, T0.AddMinutes(5), "artıq lazım deyil bu slot");
        Assert.Equal(OpenShiftStatus.Cancelled, p.Status);
        Assert.True(p.Status.IsFinal());

        // Cancelled-dan geri keçid yoxdur — yenidən açmaq YENİ elandır.
        Assert.Throws<InvalidOperationException>(() => p.Claim(Emp, T0.AddMinutes(10)));
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static OpenShiftPosting Make() =>
        new(Guid.NewGuid(), Tenant, Slot, Poster, T0);
}
