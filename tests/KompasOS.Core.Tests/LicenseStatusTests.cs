using System;
using KompasOS.Core.Domain.Licensing;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3.11 — <see cref="LicenseStatus.Evaluate"/> vəziyyət keçidləri.</summary>
public class LicenseStatusTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset ExpiresAt = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Before_Expiry_Is_Active()
    {
        var status = LicenseStatus.Evaluate(Tenant, ExpiresAt, graceDays: 5, isBlockedByVendor: false,
            now: ExpiresAt.AddDays(-1));
        Assert.Equal(LicenseState.Active, status.State);
        Assert.True(status.IsUsable);
    }

    [Fact]
    public void After_Expiry_Within_Grace_Is_Grace()
    {
        var status = LicenseStatus.Evaluate(Tenant, ExpiresAt, graceDays: 5, isBlockedByVendor: false,
            now: ExpiresAt.AddDays(2));
        Assert.Equal(LicenseState.Grace, status.State);
        Assert.True(status.IsUsable);
        Assert.NotNull(status.OfflineGraceDaysLeft());
    }

    [Fact]
    public void After_Grace_Window_Is_Expired()
    {
        var status = LicenseStatus.Evaluate(Tenant, ExpiresAt, graceDays: 5, isBlockedByVendor: false,
            now: ExpiresAt.AddDays(10));
        Assert.Equal(LicenseState.Expired, status.State);
        Assert.False(status.IsUsable);
        Assert.Null(status.OfflineGraceDaysLeft());
    }

    [Fact]
    public void Vendor_Blocked_Overrides_Everything_Even_Before_Expiry()
    {
        var status = LicenseStatus.Evaluate(Tenant, ExpiresAt, graceDays: 5, isBlockedByVendor: true,
            now: ExpiresAt.AddDays(-30));
        Assert.Equal(LicenseState.Blocked, status.State);
        Assert.False(status.IsUsable);
    }

    [Fact]
    public void Negative_Grace_Days_Rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LicenseStatus.Evaluate(Tenant, ExpiresAt, graceDays: -1, isBlockedByVendor: false, now: ExpiresAt));
    }

    [Fact]
    public void Non_Utc_Moment_Rejected()
    {
        var local = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.FromHours(4));
        Assert.Throws<ArgumentException>(() =>
            LicenseStatus.Evaluate(Tenant, ExpiresAt, graceDays: 5, isBlockedByVendor: false, now: local));
    }
}
