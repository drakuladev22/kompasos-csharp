using System;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Yeni bildiriş səsi (sahib, 2026-09-27: «notifications-a səs də əlavə et») — səs YALNIZ
/// əvvəl görülməmiş oxunmamış şəxsi bildiriş gələndə çalınır.
/// </summary>
public class NewNotificationDetectorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 27, 9, 0, 0, TimeSpan.Zero);

    private static InboxNotification Row(Guid id, bool unread = true, bool broadcast = false) =>
        new(id, "TASK", "Sizə yeni tapşırıq verildi", "…", false, broadcast, T0, unread ? null : T0);

    /// <summary>Hər açılışda köhnə oxunmamışlar üçün səs çalınsaydı səs mənasızlaşardı.</summary>
    [Fact]
    public void The_first_look_after_login_is_silent()
    {
        var d = new NewNotificationDetector();

        Assert.False(d.Observe(new[] { Row(Guid.NewGuid()), Row(Guid.NewGuid()) }));
    }

    [Fact]
    public void A_notification_not_seen_before_rings()
    {
        var d = new NewNotificationDetector();
        var old = Row(Guid.NewGuid());
        d.Observe(new[] { old });

        Assert.True(d.Observe(new[] { old, Row(Guid.NewGuid()) }));
        Assert.False(d.Observe(new[] { old }));
    }

    /// <summary>Bir oxunub, biri gəlib — say eyni qalır, amma bildiriş YENİdir.</summary>
    [Fact]
    public void A_new_notification_rings_even_when_the_count_stays_the_same()
    {
        var d = new NewNotificationDetector();
        var a = Row(Guid.NewGuid());
        d.Observe(new[] { a });

        Assert.True(d.Observe(new[] { a with { ReadAt = T0 }, Row(Guid.NewGuid()) }));
    }

    [Fact]
    public void Broadcast_rows_never_ring()
    {
        var d = new NewNotificationDetector();
        d.Observe(Array.Empty<InboxNotification>());

        Assert.False(d.Observe(new[] { Row(Guid.NewGuid(), broadcast: true) }));
    }

    /// <summary>Başqa istifadəçi girəndə onun köhnə bildirişləri «yeni» deyil.</summary>
    [Fact]
    public void After_a_reset_the_next_look_is_a_silent_baseline_again()
    {
        var d = new NewNotificationDetector();
        d.Observe(Array.Empty<InboxNotification>());
        d.Reset();

        Assert.False(d.Observe(new[] { Row(Guid.NewGuid()) }));
    }
}
