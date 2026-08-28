using System;
using KompasOS.Core.Domain.ShiftHandoff;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 5.3 — <see cref="ShiftHandoffNote"/> invariantları:
/// hədd Root parametridir, öz qeydini özü qəbul etmir, ikinci qəbul bloklanır, görünmə pəncərəsi.</summary>
public class ShiftHandoffNoteTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Author = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid NextShift = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateOnly WorkDate = new(2026, 3, 1);
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Empty_Note_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new ShiftHandoffNote(
            Guid.NewGuid(), Tenant, Store, Author, "   ", WorkDate, T0, maxLength: 500));
    }

    [Fact]
    public void MaxLength_Comes_From_Caller_Not_Class()
    {
        // Root parametridir: sinifdəki sabit tavan mənasını itirərdi.
        var note = new string('a', 500);
        // maxLength=100 → uzun mətn rədd olunur.
        Assert.Throws<InvalidOperationException>(() => new ShiftHandoffNote(
            Guid.NewGuid(), Tenant, Store, Author, note, WorkDate, T0, maxLength: 100));
        // maxLength=1000 → keçir.
        var ok = new ShiftHandoffNote(Guid.NewGuid(), Tenant, Store, Author, note, WorkDate, T0, maxLength: 1000);
        Assert.Equal(500, ok.Note.Length);
    }

    [Fact]
    public void Ack_Pair_Must_Be_Both_Set_Or_Both_Null_On_Reconstruction()
    {
        // Yarımçıq cütlə repository bərpası — invariant pozulur.
        Assert.Throws<InvalidOperationException>(() => new ShiftHandoffNote(
            Guid.NewGuid(), Tenant, Store, Author, "kassa boş qalıb", WorkDate, T0, 500,
            acknowledgedBy: NextShift, acknowledgedAt: null));
        Assert.Throws<InvalidOperationException>(() => new ShiftHandoffNote(
            Guid.NewGuid(), Tenant, Store, Author, "kassa boş qalıb", WorkDate, T0, 500,
            acknowledgedBy: null, acknowledgedAt: T0.AddHours(1)));
    }

    [Fact]
    public void Fresh_Note_Is_Visible_Within_Window_And_Not_Acknowledged()
    {
        var n = Make();
        Assert.False(n.IsAcknowledged);
        Assert.True(n.IsVisibleAt(T0.AddHours(1), visibilityHours: 12));
        Assert.False(n.IsVisibleAt(T0.AddHours(13), visibilityHours: 12));
    }

    [Fact]
    public void Visibility_Zero_Or_Past_Creation_Hides_Note()
    {
        var n = Make();
        // Yaradılışdan əvvəlki an: negative age → görünmür.
        Assert.False(n.IsVisibleAt(T0.AddMinutes(-1), visibilityHours: 12));
    }

    [Fact]
    public void Author_Cannot_Acknowledge_Own_Note()
    {
        var n = Make();
        Assert.Throws<InvalidOperationException>(() => n.Acknowledge(Author, T0.AddHours(1)));
    }

    [Fact]
    public void Acknowledge_Is_One_Shot()
    {
        var n = Make();
        n.Acknowledge(NextShift, T0.AddHours(1));
        Assert.True(n.IsAcknowledged);
        Assert.Equal(NextShift, n.AcknowledgedBy);

        // İkinci Acknowledge — «kim təhvil aldı» sualının cavabı dəyişməsin.
        Assert.Throws<InvalidOperationException>(() => n.Acknowledge(NextShift, T0.AddHours(2)));
    }

    [Fact]
    public void Acknowledged_Note_Is_Not_Visible_Any_More()
    {
        var n = Make();
        n.Acknowledge(NextShift, T0.AddHours(1));
        Assert.False(n.IsVisibleAt(T0.AddHours(2), visibilityHours: 12));
    }

    private static ShiftHandoffNote Make() =>
        new(Guid.NewGuid(), Tenant, Store, Author, "kassa boş qalıb", WorkDate, T0, maxLength: 500);
}
