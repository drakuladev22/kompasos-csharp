using System;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Vendor;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — <see cref="KillSwitchOrder"/> aqreqatının 4 struktur şərti:
/// səbəb 100+ simvol, dataExportUrl var, effectiveAt 24+ saat gələcəkdə, audit möhürü.</summary>
public class KillSwitchOrderTests
{
    private static readonly Guid Order = new("dddddddd-dddd-dddd-dddd-dddddddddddd");
    private static readonly Guid Tenant = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Master = new("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private const string LongReason =
        "Müqavilə pozuntusu — vendor rekvizitləri saxta cihaza kopyalanıb, forensik tərəfindən aşkar edildi, "
      + "detallı hesabat NDA çərçivəsində saxlanılır və hüquq şöbəsi ilə razılaşdırılıb.";
    private const string ExportUrl = "https://vendor.example/exports/tenant-abc.zip";

    [Fact]
    public void Ctor_Rejects_Short_Reason()
    {
        Assert.Throws<InvalidOperationException>(() => new KillSwitchOrder(
            Order, Tenant, Master, T0, T0.AddHours(48), reason: "qısa səbəb", dataExportUrl: ExportUrl));
    }

    [Fact]
    public void Ctor_Rejects_Missing_Export_Url()
    {
        Assert.Throws<InvalidOperationException>(() => new KillSwitchOrder(
            Order, Tenant, Master, T0, T0.AddHours(48), reason: LongReason, dataExportUrl: ""));
    }

    [Fact]
    public void Ctor_Rejects_Insufficient_Notice_Period()
    {
        // 23 saat 59 dəqiqə — 24 saat aşağı həddindən aşağı.
        Assert.Throws<InvalidOperationException>(() => new KillSwitchOrder(
            Order, Tenant, Master, T0, T0.AddHours(23).AddMinutes(59),
            reason: LongReason, dataExportUrl: ExportUrl));
    }

    [Fact]
    public void Execute_Blocked_Before_AuditSealed()
    {
        var order = Make();
        var sub = MakeSub();
        Assert.Throws<InvalidOperationException>(() =>
            order.Execute(sub, T0.AddHours(48))); // audit möhürü yoxdur → şərt 4
    }

    [Fact]
    public void Execute_Blocked_Before_EffectiveAt()
    {
        var order = Make();
        order.MarkAuditSealed(T0.AddMinutes(1));
        var sub = MakeSub();
        Assert.Throws<InvalidOperationException>(() =>
            order.Execute(sub, T0.AddHours(23))); // hələ effective deyil
    }

    [Fact]
    public void Execute_Marks_Subscription_KillSwitched()
    {
        var order = Make();
        order.MarkAuditSealed(T0.AddMinutes(1));
        var sub = MakeSub();

        order.Execute(sub, T0.AddHours(48));
        Assert.Equal(KillSwitchStatus.Executed, order.Status);
        Assert.Equal(TenantSubscriptionStatus.KillSwitched, sub.Status);
        Assert.NotNull(order.ExecutedAt);
    }

    [Fact]
    public void MarkAuditSealed_Is_Idempotent()
    {
        var order = Make();
        order.MarkAuditSealed(T0.AddMinutes(1));
        var first = order.AuditSealedAt;
        order.MarkAuditSealed(T0.AddMinutes(5));
        Assert.Equal(first, order.AuditSealedAt);
    }

    [Fact]
    public void Cancel_Only_On_Prepared_Order()
    {
        var order = Make();
        order.Cancel(Master, T0.AddHours(1), "razılaşma bərpa olundu");
        Assert.Equal(KillSwitchStatus.Cancelled, order.Status);
        Assert.Throws<InvalidOperationException>(() =>
            order.Cancel(Master, T0.AddHours(2), "təkrar cəhd blocked"));
    }

    private static KillSwitchOrder Make() =>
        new(Order, Tenant, Master, T0, T0.AddHours(48), LongReason, ExportUrl);

    private static TenantSubscription MakeSub() =>
        new(Guid.NewGuid(), Tenant, "KEY-1", T0, T0.AddDays(30), graceDays: 7);
}
