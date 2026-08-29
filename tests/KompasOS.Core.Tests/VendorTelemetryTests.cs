using System;
using System.Linq;
using System.Reflection;
using KompasOS.Core.Domain.Vendor;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — <see cref="VendorTelemetry"/> PII qadağa təminatı və pəncərə validasiyası.</summary>
public class VendorTelemetryTests
{
    private static readonly Guid Tenant = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Ctor_Requires_Utc_Period()
    {
        Assert.Throws<ArgumentException>(() => new VendorTelemetry(
            Guid.NewGuid(), Tenant,
            periodStart: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.FromHours(4)),
            periodEnd: T0.AddHours(2),
            dailyActiveUsers: 5, totalFinesIssued: 2, syncConflicts: 0, crashCount: 0,
            appVersion: "1.0.0"));
    }

    [Fact]
    public void Ctor_Rejects_Too_Short_Period()
    {
        Assert.Throws<InvalidOperationException>(() => new VendorTelemetry(
            Guid.NewGuid(), Tenant, T0, T0.AddMinutes(30),
            5, 2, 0, 0, "1.0.0"));
    }

    [Fact]
    public void Ctor_Rejects_Negative_Counters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VendorTelemetry(
            Guid.NewGuid(), Tenant, T0, T0.AddHours(24),
            dailyActiveUsers: -1, totalFinesIssued: 0, syncConflicts: 0, crashCount: 0,
            appVersion: "1.0.0"));
    }

    [Fact]
    public void Ctor_Rejects_Missing_App_Version()
    {
        Assert.Throws<InvalidOperationException>(() => new VendorTelemetry(
            Guid.NewGuid(), Tenant, T0, T0.AddHours(24), 5, 2, 0, 0, ""));
    }

    [Fact]
    public void Valid_Telemetry_Records_Reported_Event()
    {
        var t = new VendorTelemetry(Guid.NewGuid(), Tenant, T0, T0.AddHours(24), 5, 2, 0, 0, "1.0.0");
        var evt = Assert.IsType<VendorTelemetryReportedEvent>(Assert.Single(t.CollectEvents()));
        Assert.Equal(Tenant, evt.TenantId);
    }

    // ─────────────────────────── PII KOMPİLYASİYA-VAXTI TƏMİNATI ─────────────────────────── //
    // Bu testlər reflection ilə tipin səthini yoxlayır: PII sahələri fiziki olaraq yoxdur.
    // Ona görə "yanlışlıqla employee siyahısı vermək" mümkün deyil — parametr belə mövcud deyil.

    [Theory]
    [InlineData("EmployeeId")]
    [InlineData("Employees")]
    [InlineData("FullName")]
    [InlineData("Phone")]
    [InlineData("Pin")]
    [InlineData("Email")]
    public void Telemetry_Type_Has_No_Pii_Members(string forbidden)
    {
        var members = typeof(VendorTelemetry).GetMembers(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.DoesNotContain(members, m =>
            string.Equals(m.Name, forbidden, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Telemetry_Constructor_Accepts_Only_Primitive_Parameters()
    {
        // Employee siyahısı və s. keçirmək üçün overload yoxdur — yalnız int/Guid/DateTimeOffset/string(version).
        var ctors = typeof(VendorTelemetry).GetConstructors();
        foreach (var ctor in ctors)
        {
            foreach (var p in ctor.GetParameters())
            {
                var t = p.ParameterType;
                var isAllowed =
                    t == typeof(int) || t == typeof(Guid) || t == typeof(DateTimeOffset) || t == typeof(string);
                Assert.True(isAllowed,
                    $"Konstruktor parametri '{p.Name}' ({t.Name}) icazə verilmiş primitive/Guid siyahısında deyil — " +
                    "PII sızmasına açıq qapı ola bilər.");
            }
        }
    }
}
