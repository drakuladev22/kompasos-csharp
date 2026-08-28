using System;
using KompasOS.Core.Domain.Devices;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC — <see cref="RegisteredDevice"/> invariantları:
/// vəziyyət maşını, aktiv=filial invariantı, DEVICE-1 aparat izi axını, lisenziya sayğacı qaydası.</summary>
public class RegisteredDeviceTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store2 = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Admin = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DeviceFingerprint Fp1 = new(new string('a', 32));
    private static readonly DeviceFingerprint Fp2 = new(new string('b', 32));

    // ─────────────────────────── YARADILIŞ ─────────────────────────── //

    [Fact]
    public void Fingerprint_Must_Be_32_Chars()
    {
        Assert.Throws<ArgumentException>(() => new DeviceFingerprint("short"));
        Assert.Throws<ArgumentException>(() => new DeviceFingerprint(new string('x', 33)));
    }

    [Fact]
    public void ShortCode_Cannot_Be_Blank()
    {
        Assert.Throws<ArgumentException>(() => Make(shortCode: "  "));
    }

    [Fact]
    public void Active_Without_Store_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new RegisteredDevice(
            Guid.NewGuid(), Tenant, Fp1, "AB12", "PC-01", DeviceType.Kiosk, T0,
            status: DeviceStatus.Active, storeId: null));
    }

    [Fact]
    public void Fresh_Device_Is_Pending_And_Not_Operational()
    {
        var d = Make();
        Assert.Equal(DeviceStatus.PendingApproval, d.Status);
        Assert.False(d.IsOperational);
        Assert.False(d.CountsTowardLicense());   // pending sayılmır
        Assert.Throws<DeviceNotApprovedException>(() => d.RequireOperational());
        Assert.IsType<DeviceRegisteredEvent>(Assert.Single(d.CollectEvents()));
    }

    // ─────────────────────────── APPROVE ─────────────────────────── //

    [Fact]
    public void Approve_Only_From_Pending()
    {
        var d = Make();
        d.Approve(Store, "Ön Kiosk", DeviceType.Kiosk, Admin, T0.AddMinutes(5));
        Assert.Throws<InvalidOperationException>(() =>
            d.Approve(Store, "Yenidən", DeviceType.Kiosk, Admin, T0.AddMinutes(10)));
    }

    [Fact]
    public void Approve_Requires_Non_Empty_DeviceName()
    {
        var d = Make();
        Assert.Throws<InvalidOperationException>(() =>
            d.Approve(Store, "   ", DeviceType.Kiosk, Admin, T0.AddMinutes(5)));
    }

    [Fact]
    public void Approved_Device_Is_Operational_And_Counts_Toward_License()
    {
        var d = Make();
        d.Approve(Store, "Ön Kiosk", DeviceType.Kiosk, Admin, T0.AddMinutes(5));
        Assert.Equal(DeviceStatus.Active, d.Status);
        Assert.True(d.IsOperational);
        Assert.True(d.CountsTowardLicense());
        Assert.Equal(Admin, d.ApprovedBy);
    }

    [Fact]
    public void AutomaticApprove_Allows_Null_ApprovedBy()
    {
        // DEVICE_APPROVAL_REQUIRED=0 → süni identifikator uydurmaq audit izini yalanlaşdırardı.
        var d = Make();
        d.Approve(Store, "auto", DeviceType.Kiosk, approvedBy: null, T0.AddMinutes(5));
        Assert.Null(d.ApprovedBy);
    }

    // ─────────────────────────── BLOCK ─────────────────────────── //

    [Fact]
    public void Block_Is_Idempotent()
    {
        var d = Approved();
        d.Block("passivləşdi", null, T0.AddDays(30));
        var count1 = d.CollectEvents();
        d.Block("yenə", null, T0.AddDays(31));
        // İkinci Block heç bir hadisə yazmır.
        Assert.Empty(d.CollectEvents());
    }

    [Fact]
    public void Blocked_Device_Is_Not_Operational_And_Does_Not_Count_License()
    {
        // Bloklamanın MƏQSƏDİ yeri boşaltmaqdır.
        var d = Approved();
        d.Block("passivləşdi", null, T0.AddDays(30));
        Assert.False(d.IsOperational);
        Assert.False(d.CountsTowardLicense());
    }

    // ─────────────────────────── REACTIVATE (DEVICE-1) ─────────────────────────── //

    [Fact]
    public void Reactivate_With_Store_Returns_To_Active()
    {
        var d = Approved();
        d.Block("qəbz", Admin, T0.AddDays(10));
        var newStatus = d.Reactivate(Admin, T0.AddDays(11));
        Assert.Equal(DeviceStatus.Active, newStatus);
        Assert.Equal(Admin, d.ApprovedBy);
    }

    [Fact]
    public void Reactivate_Without_Store_Falls_Back_To_Pending()
    {
        // Heç vaxt təsdiqlənməmiş cihaz bloklandıqda əvvəllər əbədi kilid var idi (DEVICE-1).
        var d = Make();
        d.Block("passivləşdi", null, T0.AddHours(1));
        var newStatus = d.Reactivate(Admin, T0.AddHours(2));
        Assert.Equal(DeviceStatus.PendingApproval, newStatus);
        Assert.Null(d.ApprovedBy);   // «kimsə təsdiqləyib» yalanı yazılmır
    }

    [Fact]
    public void Reactivate_Only_From_Blocked()
    {
        var d = Approved();
        Assert.Throws<InvalidOperationException>(() => d.Reactivate(Admin, T0.AddHours(1)));
    }

    // ─────────────────────────── REASSIGN STORE ─────────────────────────── //

    [Fact]
    public void ReassignStore_Blocked_For_Pending_Device()
    {
        var d = Make();
        Assert.Throws<InvalidOperationException>(() => d.ReassignStore(Store2, T0.AddMinutes(5)));
    }

    [Fact]
    public void ReassignStore_Keeps_Status()
    {
        var d = Approved();
        d.ReassignStore(Store2, T0.AddMinutes(5));
        Assert.Equal(Store2, d.StoreId);
        Assert.Equal(DeviceStatus.Active, d.Status);   // təsdiqi ləğv etmir
    }

    // ─────────────────────────── FINGERPRINT (DEVICE-1) ─────────────────────────── //

    [Fact]
    public void Verify_Matching_Fingerprint_Clears_Pending()
    {
        var d = Approved();
        d.VerifyFingerprint(Fp2);   // yeni iz — pending yazılır
        Assert.Equal(Fp2, d.PendingFingerprint);

        d.VerifyFingerprint(Fp1);   // aparat geri qaytarıldı
        Assert.True(d.VerifyFingerprint(Fp1));
        Assert.Null(d.PendingFingerprint);
    }

    [Fact]
    public void Verify_Only_Records_Event_When_Pending_Changes()
    {
        var d = Approved();
        d.CollectEvents();

        Assert.False(d.VerifyFingerprint(Fp2));
        Assert.Single(d.CollectEvents(), e => e is DeviceFingerprintChangedEvent);

        // İkinci dəfə eyni Fp2 — pending artıq eynidir, təkrar hadisə yazılmır.
        Assert.False(d.VerifyFingerprint(Fp2));
        Assert.Empty(d.CollectEvents());
    }

    [Fact]
    public void AcceptFingerprint_Blocks_When_No_Pending()
    {
        var d = Approved();
        Assert.Throws<InvalidOperationException>(() => d.AcceptFingerprint(Admin, T0.AddHours(1)));
    }

    [Fact]
    public void AcceptFingerprint_Swaps_Stored_And_Clears_Pending()
    {
        var d = Approved();
        d.VerifyFingerprint(Fp2);
        var previous = d.AcceptFingerprint(Admin, T0.AddHours(1));
        Assert.Equal(Fp1, previous);
        Assert.Equal(Fp2, d.Fingerprint);
        Assert.Null(d.PendingFingerprint);
    }

    // ─────────────────────────── INAKTIVLIK ─────────────────────────── //

    [Fact]
    public void IsInactive_Uses_RegisteredAt_When_Never_Seen()
    {
        // Təsdiqlənib heç açılmayan cihaz «təzə» qalmasın deyə.
        var d = Approved();   // last_seen = T0.AddMinutes(5) (approve içində)
        Assert.False(d.IsInactive(T0.AddMinutes(6), TimeSpan.FromDays(1)));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static RegisteredDevice Make(string shortCode = "AB12") =>
        new(Guid.NewGuid(), Tenant, Fp1, shortCode, "PC-01", DeviceType.Kiosk, T0);

    private static RegisteredDevice Approved()
    {
        var d = Make();
        d.Approve(Store, "Ön Kiosk", DeviceType.Kiosk, Admin, T0.AddMinutes(5));
        return d;
    }
}
