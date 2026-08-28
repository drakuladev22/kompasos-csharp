using System;
using KompasOS.Core.Domain.BreakGlass;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 5.4 — Break-glass fövqəladə giriş invariantları:
/// self-designation qadağası, self-approval qadağası, vaxt-məhdud səlahiyyət, uzatma yoxdur.</summary>
public class BreakGlassTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Trustee1 = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Trustee2 = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── TRUSTEE ─────────────────────────── //

    [Fact]
    public void Root_Cannot_Designate_Self_As_Trustee()
    {
        Assert.Throws<InvalidOperationException>(() => new BreakGlassTrustee(
            Guid.NewGuid(), Tenant, employeeId: Root, designatedBy: Root, designatedAt: T0));
    }

    [Fact]
    public void Trustee_Revocation_State_Must_Be_Consistent()
    {
        // is_active=false amma revokedAt=null → invalid
        Assert.Throws<InvalidOperationException>(() => new BreakGlassTrustee(
            Guid.NewGuid(), Tenant, Trustee1, Root, T0,
            isActive: false, revokedBy: Root, revokedAt: null));
    }

    [Fact]
    public void Trustee_Revoke_Is_Idempotent_Blocked()
    {
        var t = new BreakGlassTrustee(Guid.NewGuid(), Tenant, Trustee1, Root, T0);
        t.Revoke(Root, T0.AddDays(1));
        Assert.False(t.IsActive);
        Assert.Throws<InvalidOperationException>(() => t.Revoke(Root, T0.AddDays(2)));
    }

    // ─────────────────────────── GRANT — SORĞU ─────────────────────────── //

    [Fact]
    public void Short_Reason_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new BreakGlassGrant(
            Guid.NewGuid(), Tenant, Trustee1, "qısa", T0, T0.AddMinutes(30)));
    }

    [Fact]
    public void Fresh_Grant_Is_Pending_And_Not_Effective()
    {
        var g = Make();
        Assert.True(g.IsPending);
        Assert.False(g.IsEffectiveAt(T0.AddMinutes(1)));
        Assert.IsType<BreakGlassRequestedEvent>(Assert.Single(g.CollectEvents()));
    }

    // ─────────────────────────── APPROVE (VƏZİFƏ AYRILIĞI) ─────────────────────────── //

    [Fact]
    public void Requester_Cannot_Approve_Own_Grant()
    {
        var g = Make();
        Assert.Throws<InvalidOperationException>(() =>
            g.Approve(Trustee1, T0.AddMinutes(5), durationMinutes: 60));
    }

    [Fact]
    public void Approve_Beyond_ApprovalWindow_Blocked()
    {
        var g = new BreakGlassGrant(Guid.NewGuid(), Tenant, Trustee1,
            "səbəb ən azı on simvol", T0, approvalExpiresAt: T0.AddMinutes(30));
        Assert.Throws<InvalidOperationException>(() =>
            g.Approve(Trustee2, T0.AddMinutes(31), durationMinutes: 60));
    }

    [Fact]
    public void Approve_Requires_Positive_Duration()
    {
        var g = Make();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            g.Approve(Trustee2, T0.AddMinutes(5), durationMinutes: 0));
    }

    [Fact]
    public void Approve_Activates_Grant_With_Duration_Starting_From_Approval_Not_Request()
    {
        // Vacib: expires_at = approvedAt + duration (requestedAt DEYİL).
        // Təsdiq gecikməsi faktiki müddəti yeməməlidir.
        var g = Make();
        g.Approve(Trustee2, T0.AddMinutes(20), durationMinutes: 60);

        Assert.Equal(BreakGlassStatus.Active, g.Status);
        Assert.Equal(T0.AddMinutes(20 + 60), g.ExpiresAt);
        Assert.True(g.IsEffectiveAt(T0.AddMinutes(79)));
        Assert.False(g.IsEffectiveAt(T0.AddMinutes(80)));
    }

    // ─────────────────────────── REJECT vs EXPIRED (AYRICA STATUS) ─────────────────────────── //

    [Fact]
    public void Reject_Requires_Different_Approver_And_MinReason()
    {
        var g = Make();
        Assert.Throws<InvalidOperationException>(() =>
            g.Reject(Trustee1, T0.AddMinutes(5), "səbəb ən azı on simvol"));
        Assert.Throws<InvalidOperationException>(() =>
            g.Reject(Trustee2, T0.AddMinutes(5), "qısa"));

        g.Reject(Trustee2, T0.AddMinutes(5), "səbəb ən azı on simvol");
        Assert.Equal(BreakGlassStatus.Rejected, g.Status);
    }

    [Fact]
    public void ExpireIfUnapproved_Marks_Expired_Not_Rejected()
    {
        // «Kim rədd etdi?» sualı yalan cavabla dolmasın deyə ayrı status.
        var g = new BreakGlassGrant(Guid.NewGuid(), Tenant, Trustee1,
            "səbəb ən azı on simvol", T0, approvalExpiresAt: T0.AddMinutes(30));
        Assert.False(g.ExpireIfUnapproved(T0.AddMinutes(30)));    // <= expires-də yox
        Assert.True(g.ExpireIfUnapproved(T0.AddMinutes(31)));
        Assert.Equal(BreakGlassStatus.Expired, g.Status);
        // İkinci çağırış — dəyişmir.
        Assert.False(g.ExpireIfUnapproved(T0.AddMinutes(60)));
    }

    // ─────────────────────────── VAXTLI BAĞLANMA + REVOKE ─────────────────────────── //

    [Fact]
    public void ExpireIfElapsed_Only_On_Active_And_After_ExpiresAt()
    {
        var g = Make();
        g.Approve(Trustee2, T0.AddMinutes(10), durationMinutes: 30);

        Assert.False(g.ExpireIfElapsed(T0.AddMinutes(39)));
        Assert.True(g.ExpireIfElapsed(T0.AddMinutes(40)));
        Assert.Equal(BreakGlassStatus.Expired, g.Status);
    }

    [Fact]
    public void Revoke_Only_From_Active_State_And_Requires_Reason()
    {
        var pending = Make();
        Assert.Throws<InvalidOperationException>(() =>
            pending.Revoke(Root, T0.AddMinutes(5), "səbəb ən azı on simvol"));

        var active = Make();
        active.Approve(Trustee2, T0.AddMinutes(5), durationMinutes: 60);
        Assert.Throws<InvalidOperationException>(() =>
            active.Revoke(Root, T0.AddMinutes(10), "qısa"));

        active.Revoke(Root, T0.AddMinutes(10), "root qayıtdı ondan uzun");
        Assert.Equal(BreakGlassStatus.Revoked, active.Status);
        Assert.False(active.IsEffectiveAt(T0.AddMinutes(11)));
    }

    // ─────────────────────────── VENDOR SYNC İDEMPOTENTLİK ─────────────────────────── //

    [Fact]
    public void MarkVendorSynced_Preserves_First_Timestamp()
    {
        var g = Make();
        g.MarkVendorSynced(T0.AddMinutes(5));
        var first = g.VendorSyncedAt;
        g.MarkVendorSynced(T0.AddMinutes(10));
        Assert.Equal(first, g.VendorSyncedAt);   // ilk an saxlanılır
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static BreakGlassGrant Make() =>
        new(Guid.NewGuid(), Tenant, Trustee1, "səbəb ən azı on simvol", T0, T0.AddMinutes(30));
}
