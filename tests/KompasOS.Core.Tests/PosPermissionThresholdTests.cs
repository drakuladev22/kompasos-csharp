using System;
using KompasOS.Core.Domain.PosThresholds;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 4 — <see cref="PosPermissionThreshold"/> invariantları:
/// SXEM sərhədi hər zaman tətbiq olunur; Root ceiling YALNIZ yazıda; retroaktiv təsir yoxdur.</summary>
public class PosPermissionThresholdTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Admin = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HardBounds_Applied_Always_On_Construction()
    {
        // SXEM sərhədi bərpa zamanı da yoxlanır — miqrasiyadan kənar yazılmış yararsız sətir susdurulmasın.
        Assert.Throws<InvalidOperationException>(() => Make(maxDiscountPct: -1m));
        Assert.Throws<InvalidOperationException>(() => Make(maxDiscountPct: 101m));
    }

    [Fact]
    public void Inactive_Row_Requires_Deactivation_Metadata()
    {
        Assert.Throws<InvalidOperationException>(() => new PosPermissionThreshold(
            Guid.NewGuid(), Tenant, Emp, 30m, false, false, null, Admin,
            T0, T0, isActive: false, deactivatedAt: null, deactivatedBy: null));
    }

    [Fact]
    public void SetThreshold_Enforces_Root_Ceiling_Below_HardCeiling()
    {
        var t = Make();
        // Root deyir «40% üstündə heç kimə verilməsin».
        Assert.Throws<InvalidOperationException>(() => t.SetThreshold(
            maxDiscountPct: 45m, canVoid: true, canRefund: false, note: null,
            updatedBy: Admin, now: T0.AddHours(1), ceilingPct: 40m));

        // 40 və altı keçir.
        t.SetThreshold(40m, true, false, null, Admin, T0.AddHours(2), ceilingPct: 40m);
        Assert.Equal(40m, t.MaxDiscountPct);
    }

    [Fact]
    public void Root_Ceiling_Above_Hard_Falls_Back_To_Hard()
    {
        // Root səhvən 150 yazsa, `min(150, 100)` işə düşür — sxem sərhədi qırılmır.
        var t = Make();
        Assert.Throws<InvalidOperationException>(() => t.SetThreshold(
            maxDiscountPct: 101m, canVoid: true, canRefund: false, note: null,
            updatedBy: Admin, now: T0.AddHours(1), ceilingPct: 150m));
    }

    [Fact]
    public void Retroactive_Ceiling_Change_Does_Not_Break_Existing_Rows()
    {
        // Feature Toggle retroaktiv təsir etmir: dünənki qeyd 60%-lə var, bugün Root 40% qoyur.
        var t = new PosPermissionThreshold(
            Guid.NewGuid(), Tenant, Emp, maxDiscountPct: 60m,
            canVoid: false, canRefund: false, note: null, updatedBy: Admin,
            createdAt: T0, updatedAt: T0);
        // Bərpa keçdi — kod dəyişikliyi hesabına köhnə sətir sxem sərhədi daxilində qalır.
        Assert.Equal(60m, t.MaxDiscountPct);
        // YENİ yazı yeni tavanı tətbiq edir:
        Assert.Throws<InvalidOperationException>(() => t.SetThreshold(
            60m, false, false, null, Admin, T0.AddDays(1), ceilingPct: 40m));
    }

    [Fact]
    public void SetThreshold_Reactivates_Deactivated_Row()
    {
        var t = Make();
        t.Revoke(Admin, T0.AddHours(1));
        Assert.False(t.IsActive);

        t.SetThreshold(20m, true, false, null, Admin, T0.AddHours(2));
        Assert.True(t.IsActive);
        Assert.Null(t.DeactivatedAt);
        Assert.Null(t.DeactivatedBy);
    }

    [Fact]
    public void Revoke_Idempotent_Blocked()
    {
        var t = Make();
        t.Revoke(Admin, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() => t.Revoke(Admin, T0.AddHours(2)));
    }

    [Fact]
    public void Revoke_Populates_Audit_Fields()
    {
        var t = Make();
        t.Revoke(Admin, T0.AddHours(1));
        Assert.Equal(Admin, t.DeactivatedBy);
        Assert.Equal(T0.AddHours(1), t.DeactivatedAt);
        Assert.Equal(Admin, t.UpdatedBy);
    }

    private static PosPermissionThreshold Make(decimal maxDiscountPct = 30m) =>
        new(Guid.NewGuid(), Tenant, Emp, maxDiscountPct,
            canVoid: false, canRefund: false, note: null, updatedBy: Admin,
            createdAt: T0, updatedAt: T0);
}
