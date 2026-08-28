using System;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 7 — <see cref="EmployeeDocument"/> invariantları:
/// DocType dəyişməzliyi, soft delete, bitmə tarixi konvensiyası, blok göstəricisi.</summary>
public class EmployeeDocumentTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Uploader = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Admin = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateOnly Today = new(2026, 3, 1);
    private static readonly DateOnly Expiry = new(2026, 3, 5);
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Short_DocType_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new EmployeeDocument(
            Guid.NewGuid(), Tenant, Emp, docType: "A",
            docNumber: null, fileRef: null, expiryDate: null,
            isBlocking: false, uploadedBy: Uploader,
            createdAt: T0, updatedAt: T0));
    }

    [Fact]
    public void DocType_Is_Normalized_To_UpperInvariant()
    {
        var d = Make(docType: "muqavile");
        Assert.Equal("MUQAVILE", d.DocType);
    }

    [Fact]
    public void Inactive_Reconstruction_Requires_All_Deactivation_Fields()
    {
        Assert.Throws<InvalidOperationException>(() => new EmployeeDocument(
            Guid.NewGuid(), Tenant, Emp, "MUQAVILE", null, null, null, false,
            Uploader, T0, T0,
            isActive: false, deactivatedAt: T0.AddDays(1), deactivatedBy: null,
            deactivationReason: "səbəb var"));
    }

    // ─────────────────────────── UPDATE ─────────────────────────── //

    [Fact]
    public void Update_Only_When_Active()
    {
        var d = Make();
        d.Deactivate("artıq lazım deyil", Admin, T0.AddDays(1));
        Assert.Throws<InvalidOperationException>(() =>
            d.Update(docNumber: "AB-1", expiryDate: Expiry, isBlocking: true, T0.AddDays(2)));
    }

    [Fact]
    public void Update_Changes_Number_Expiry_Blocking_But_Not_DocType()
    {
        var d = Make();
        d.Update(docNumber: "AB-1", expiryDate: Expiry, isBlocking: true, T0.AddHours(1));
        Assert.Equal("AB-1", d.DocNumber);
        Assert.Equal(Expiry, d.ExpiryDate);
        Assert.True(d.IsBlocking);
        Assert.Equal("MUQAVILE", d.DocType);   // DƏYİŞMİR
    }

    [Fact]
    public void AttachFile_Requires_NonEmpty()
    {
        var d = Make();
        Assert.Throws<InvalidOperationException>(() => d.AttachFile("  ", T0.AddHours(1)));
    }

    // ─────────────────────────── DEACTIVATE ─────────────────────────── //

    [Fact]
    public void Deactivate_Requires_Reason_MinLength()
    {
        var d = Make();
        Assert.Throws<InvalidOperationException>(() =>
            d.Deactivate("ok", Admin, T0.AddHours(1)));
    }

    [Fact]
    public void Deactivate_Is_Idempotent_Blocked()
    {
        var d = Make();
        d.Deactivate("artıq lazım deyil", Admin, T0.AddHours(1));
        Assert.Throws<InvalidOperationException>(() =>
            d.Deactivate("yenidən", Admin, T0.AddHours(2)));
    }

    // ─────────────────────────── EXPIRY KONVENSIYASI ─────────────────────────── //

    [Fact]
    public void ExpiryDate_Null_Means_Never_Expires()
    {
        var d = Make(expiryDate: null);
        Assert.False(d.IsExpiredOn(new DateOnly(2100, 1, 1)));
    }

    [Fact]
    public void On_ExpiryDate_Itself_Document_Is_Still_Valid()
    {
        // «Sənəd o günün sonuna qədər qüvvədədir» — standart müqavilə konvensiyası.
        var d = Make(expiryDate: Today);
        Assert.False(d.IsExpiredOn(Today));   // ÖZÜ hələ bitmiş sayılmır
        Assert.True(d.IsExpiredOn(Today.AddDays(1)));
    }

    private static EmployeeDocument Make(string docType = "MUQAVILE", DateOnly? expiryDate = null) =>
        new(Guid.NewGuid(), Tenant, Emp, docType,
            docNumber: null, fileRef: null, expiryDate: expiryDate,
            isBlocking: false, uploadedBy: Uploader,
            createdAt: T0, updatedAt: T0);
}
