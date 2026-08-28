using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Branding;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Branding;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC TENANT-1 Faza 2 — <see cref="TenantBrandingUseCase"/> invariantları:
/// oxumaq icazə tələb etmir; yazmaq CanManageSystemLimits; açıq rəng RƏDD OLUNMUR, xəbərdarlıq qaytarır.
/// </summary>
public class TenantBrandingUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] PngHeader = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };

    [Fact]
    public async Task Get_Returns_Default_When_No_Row()
    {
        var uc = MakeUc(new Repo(), grantsPermission: false);
        var b = await uc.GetAsync(Tenant);
        Assert.NotNull(b);
        Assert.Equal("KompasOS", b.CompanyName);
    }

    [Fact]
    public async Task Update_Denied_Without_Permission()
    {
        var uc = MakeUc(new Repo(), grantsPermission: false);
        var r = await uc.UpdateAsync(Tenant, Root, "Yeni Şirkət", null, null);
        Assert.Equal(BrandingOutcome.NotAuthorized, r.Outcome);
    }

    [Fact]
    public async Task Update_Success_Persists_Name()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, grantsPermission: true);
        var r = await uc.UpdateAsync(Tenant, Root, "Yeni Şirkət", null, null);
        Assert.Equal(BrandingOutcome.Ok, r.Outcome);
        Assert.Equal("Yeni Şirkət", r.Branding!.CompanyName);
    }

    [Fact]
    public async Task Update_Bad_Png_Rejected()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.UpdateAsync(Tenant, Root, null, new byte[] { 1, 2, 3 }, null);
        Assert.Equal(BrandingOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Update_Bad_Color_Rejected()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.UpdateAsync(Tenant, Root, null, null, "not-a-color");
        Assert.Equal(BrandingOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Light_Color_Accepted_With_Warning()
    {
        // Açıq rəng qadağan deyil — xəbərdarlıq qaytarır (müştəri özü qərar verir).
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.UpdateAsync(Tenant, Root, null, null, "#FFFFFF");
        Assert.Equal(BrandingOutcome.Ok, r.Outcome);
        Assert.NotEmpty(r.AccessibilityWarning);
    }

    [Fact]
    public async Task Dark_Color_Accepted_Without_Warning()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.UpdateAsync(Tenant, Root, null, null, "#1F2937");
        Assert.Equal(BrandingOutcome.Ok, r.Outcome);
        Assert.Empty(r.AccessibilityWarning);
    }

    [Fact]
    public async Task Clear_Logo_Removes_Without_Touching_Name()
    {
        var repo = new Repo
        {
            Existing = TenantBranding.Hydrate(Tenant, "Şirkət", PngHeader, "#000000", Root, T0)
        };
        var uc = MakeUc(repo, grantsPermission: true);
        var r = await uc.UpdateAsync(Tenant, Root, null, null, null, clearLogo: true);
        Assert.Equal(BrandingOutcome.Ok, r.Outcome);
        Assert.Null(r.Branding!.LogoPng);
        Assert.Equal("Şirkət", r.Branding.CompanyName);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static TenantBrandingUseCase MakeUc(Repo repo, bool grantsPermission)
        => new(repo, new FakePermissions(grantsPermission),
               new StaticClock(T0, TimeTrustLevel.ServerVerified), new NoopDispatcher(), new NoopAudit());

    private sealed class Repo : ITenantBrandingRepository
    {
        public TenantBranding? Existing { get; set; }
        public Task<TenantBranding?> GetAsync(Guid t, CancellationToken ct = default) => Task.FromResult(Existing);
        public Task SaveAsync(TenantBranding b, CancellationToken ct = default) { Existing = b; return Task.CompletedTask; }
    }

    private sealed class FakePermissions : IPermissionService
    {
        private readonly bool _grant;
        public FakePermissions(bool grant) => _grant = grant;
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(_grant);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(_grant);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t; private readonly TimeTrustLevel _tr;
        public StaticClock(DateTimeOffset t, TimeTrustLevel tr) { _t = t; _tr = tr; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) => Task.FromResult((_t, _tr));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    { public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class NoopAudit : IAuditLog
    { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
