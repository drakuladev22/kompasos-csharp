using System;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Vendor;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — <see cref="TenantSubscription"/> aqreqatının invariantları:
/// status keçidləri hadisə yayır, kill-switch birbaşa keçid QADAĞAN, səbəb minimum uzunluğu.</summary>
public class TenantSubscriptionTests
{
    private static readonly Guid Sub = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Tenant = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Master = new("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly DateTimeOffset T0 = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Ctor_Rejects_Non_Utc()
    {
        Assert.Throws<ArgumentException>(() => new TenantSubscription(
            Sub, Tenant, "KEY-1",
            activationDate: new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.FromHours(4)),
            nextCheckAt: T0, graceDays: 7));
    }

    [Fact]
    public void SetStatus_Requires_Reason_Length()
    {
        var s = Make();
        Assert.Throws<InvalidOperationException>(() =>
            s.SetStatus(TenantSubscriptionStatus.Grace, Master, T0, "qısa"));
    }

    [Fact]
    public void SetStatus_Records_Event()
    {
        var s = Make();
        s.SetStatus(TenantSubscriptionStatus.Grace, Master, T0, "ödəniş gecikməsi");
        var evt = Assert.IsType<TenantSubscriptionStatusChangedEvent>(Assert.Single(s.CollectEvents()));
        Assert.Equal(TenantSubscriptionStatus.Grace, evt.NewStatus);
        Assert.Equal(Master, evt.ChangedBy);
    }

    [Fact]
    public void SetStatus_KillSwitched_Blocked_Direct_Route()
    {
        // Kill-switch yalnız KillSwitchOrder aqreqatı vasitəsilə tətbiq olunmalıdır.
        var s = Make();
        Assert.Throws<InvalidOperationException>(() =>
            s.SetStatus(TenantSubscriptionStatus.KillSwitched, Master, T0, "kill-switch etmək istəyirəm"));
    }

    [Fact]
    public void SetStatus_Same_Status_Is_Idempotent()
    {
        var s = Make();
        s.SetStatus(TenantSubscriptionStatus.Active, Master, T0, "eyni statusa keç");
        Assert.Empty(s.CollectEvents()); // event yayılmır
    }

    private static TenantSubscription Make() =>
        new(Sub, Tenant, "KEY-1", T0, T0.AddDays(30), graceDays: 7);
}
