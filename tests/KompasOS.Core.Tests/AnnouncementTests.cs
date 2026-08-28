using System;
using KompasOS.Core.Domain.Announcements;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 8 — <see cref="Announcement"/> invariantları:
/// başlıq/mətn uzunluğu, əhatə ziddiyyəti, store-scoping, görüntülənmə pəncərəsi, geri çəkmə.</summary>
public class AnnouncementTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Author = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherStore = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Withdrawer = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Short_Title_Or_Message_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new Announcement(
            Guid.NewGuid(), Tenant, Author, "ab", "mesaj yaz", AnnouncementScope.All,
            Array.Empty<Guid>(), T0, T0));
        Assert.Throws<InvalidOperationException>(() => new Announcement(
            Guid.NewGuid(), Tenant, Author, "başlıq", "az", AnnouncementScope.All,
            Array.Empty<Guid>(), T0, T0));
    }

    [Fact]
    public void StoreList_Requires_At_Least_One_Target()
    {
        Assert.Throws<InvalidOperationException>(() => new Announcement(
            Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.StoreList, Array.Empty<Guid>(), T0, T0));
    }

    [Fact]
    public void All_With_TargetStores_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new Announcement(
            Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, new[] { Store }, T0, T0));
    }

    [Fact]
    public void All_Scope_Is_Visible_To_Every_Store_Including_Null()
    {
        var a = new Announcement(Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(), T0, T0);
        Assert.True(a.VisibleToStore(Store));
        Assert.True(a.VisibleToStore(OtherStore));
        Assert.True(a.VisibleToStore(null));   // mərkəz ofis işçisi
    }

    [Fact]
    public void StoreList_Visibility_Matches_Only_Listed_Stores()
    {
        var a = new Announcement(Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.StoreList, new[] { Store }, T0, T0);
        Assert.True(a.VisibleToStore(Store));
        Assert.False(a.VisibleToStore(OtherStore));
        Assert.False(a.VisibleToStore(null));   // mağazası olmayan işçi StoreList görmür
    }

    [Fact]
    public void VisibilityWindow_Zero_Or_Negative_Means_Unbounded()
    {
        var a = new Announcement(Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(), T0, T0);
        Assert.True(a.IsWithinVisibilityWindow(T0.AddYears(10), visibilityDays: 0));
        Assert.True(a.IsWithinVisibilityWindow(T0.AddYears(10), visibilityDays: -1));
    }

    [Fact]
    public void VisibilityWindow_Positive_Days_Cuts_Off_After_Expiry()
    {
        var a = new Announcement(Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(), T0, T0);
        Assert.True(a.IsWithinVisibilityWindow(T0.AddDays(29), visibilityDays: 30));
        Assert.False(a.IsWithinVisibilityWindow(T0.AddDays(30), visibilityDays: 30));
    }

    [Fact]
    public void Withdraw_Marks_Inactive_And_Second_Call_Throws()
    {
        var a = new Announcement(Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(), T0, T0);

        a.Withdraw(Withdrawer, T0.AddDays(1));
        Assert.False(a.IsActive);
        Assert.Equal(Withdrawer, a.DeactivatedBy);
        Assert.Equal(T0.AddDays(1), a.DeactivatedAt);

        Assert.Throws<InvalidOperationException>(() => a.Withdraw(Withdrawer, T0.AddDays(2)));
    }

    [Fact]
    public void Inactive_Constructed_Requires_Deactivation_Metadata()
    {
        // Repository-dən bərpa: is_active=false amma metadata yoxdur → invalid.
        Assert.Throws<InvalidOperationException>(() => new Announcement(
            Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(), T0, T0,
            isActive: false, deactivatedAt: null, deactivatedBy: null));
    }

    [Fact]
    public void Fresh_Announcement_Emits_Broadcast_Event()
    {
        var a = new Announcement(Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.StoreList, new[] { Store }, T0, T0);
        var evt = Assert.IsType<AnnouncementBroadcastEvent>(Assert.Single(a.CollectEvents()));
        Assert.Equal(AnnouncementScope.StoreList, evt.Scope);
        Assert.Equal(1, evt.StoreCount);
    }
}
