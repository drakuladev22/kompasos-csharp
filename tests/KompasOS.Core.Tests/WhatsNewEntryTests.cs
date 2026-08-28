using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.WhatsNew;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 8.2 — <see cref="WhatsNewEntry"/> invariantları.</summary>
public class WhatsNewEntryTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static WhatsNewEntry Make(SystemRole[]? targetRoles = null) => new(
        Guid.NewGuid(), Tenant, Root, "0.2.0 (avqust)", "Yeni cərimə ekranı",
        "Cərimə ekranında filtr əlavə olundu.", targetRoles ?? Array.Empty<SystemRole>(), T0);

    [Fact]
    public void Constructor_Records_Published_Event()
    {
        var entry = Make();
        var events = entry.CollectEvents();
        Assert.Single(events);
        Assert.IsType<WhatsNewPublishedEvent>(events[0]);
    }

    [Fact]
    public void Empty_TargetRoles_Visible_To_Everyone()
    {
        var entry = Make();
        Assert.True(entry.VisibleTo(SystemRole.Seller));
        Assert.True(entry.VisibleTo(SystemRole.Root));
    }

    [Fact]
    public void NonEmpty_TargetRoles_Restricts_Visibility()
    {
        var entry = Make(new[] { SystemRole.Ceo, SystemRole.HrAdmin });
        Assert.True(entry.VisibleTo(SystemRole.Ceo));
        Assert.False(entry.VisibleTo(SystemRole.Seller));
    }

    [Fact]
    public void Too_Long_VersionLabel_Rejected()
    {
        var longLabel = new string('x', 41);
        Assert.Throws<InvalidOperationException>(() => new WhatsNewEntry(
            Guid.NewGuid(), Tenant, Root, longLabel, "Başlıq", "Kifayət qədər uzun mətn",
            Array.Empty<SystemRole>(), T0));
    }

    [Fact]
    public void Short_Title_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new WhatsNewEntry(
            Guid.NewGuid(), Tenant, Root, "0.2.0", "Aa", "Kifayət qədər uzun mətn",
            Array.Empty<SystemRole>(), T0));
    }

    [Fact]
    public void Short_Body_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new WhatsNewEntry(
            Guid.NewGuid(), Tenant, Root, "0.2.0", "Başlıq", "qısa",
            Array.Empty<SystemRole>(), T0));
    }

    [Fact]
    public void Dismiss_Records_Event_Without_Changing_IsActive()
    {
        var entry = Make();
        entry.CollectEvents(); // publish hadisəsini təmizlə
        var employeeId = Guid.NewGuid();
        entry.Dismiss(employeeId, T0.AddMinutes(5));

        var events = entry.CollectEvents();
        Assert.Single(events);
        var dismissed = Assert.IsType<WhatsNewDismissedEvent>(events[0]);
        Assert.Equal(employeeId, dismissed.EmployeeId);
        Assert.True(entry.IsActive);
    }

    [Fact]
    public void Dismiss_On_Deactivated_Entry_Throws()
    {
        var entry = Make();
        entry.Deactivate();
        Assert.Throws<InvalidOperationException>(() => entry.Dismiss(Guid.NewGuid(), T0));
    }

    [Fact]
    public void Deactivate_Twice_Throws()
    {
        var entry = Make();
        entry.Deactivate();
        Assert.Throws<InvalidOperationException>(entry.Deactivate);
    }
}
