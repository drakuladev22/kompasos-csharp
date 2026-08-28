using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 3 / Faza 5 — PositionManagementUseCase invariantları.</summary>
public class PositionManagementUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Admin_Denied_Without_Flag()
    {
        var admin = MakeEmployee(SystemRole.Admin);
        var uc = MakeUc();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.CreateRoleAsync(Tenant, admin, new RoleDraft("WATCHER", "İzləyici", SystemRole.HrAdmin)));
    }

    [Fact]
    public async Task Ceo_With_Flag_Creates_Custom_Role()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManagePositions, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var repo = new StubPositions();
        var audit = new RecordingAudit();
        var uc = new PositionManagementUseCase(repo, new FixedClock(T0), audit);
        var pos = await uc.CreateRoleAsync(Tenant, ceo, new RoleDraft("REGION_LEAD", "Bölgə Lideri", SystemRole.HrAdmin));
        Assert.Equal("REGION_LEAD", pos.Code);
        Assert.False(pos.IsSystem);
        Assert.Contains(("position.created", ceo.Id), audit.Entries);
    }

    [Fact]
    public async Task Cannot_Create_Custom_Root_Role()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManagePositions, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var uc = MakeUc(ceo);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.CreateRoleAsync(Tenant, ceo, new RoleDraft("SUPER", "Superadmin", SystemRole.Root)));
    }

    [Fact]
    public async Task Camera_Type_Cannot_Be_Seller_Priority()
    {
        // Kamera-tipli custom rol satıcı pilləsində olarsa dolayı cərimə hüququ verərdi.
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManagePositions, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var uc = MakeUc(ceo);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.CreateRoleAsync(Tenant, ceo, new RoleDraft("KAM_SATICI", "Kamera Satıcı", SystemRole.Seller, IsCameraType: true)));
    }

    [Fact]
    public async Task Cannot_Reuse_System_Code()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManagePositions, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var uc = MakeUc(ceo);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.CreateRoleAsync(Tenant, ceo, new RoleDraft("CEO", "İkinci CEO", SystemRole.HrAdmin)));
    }

    [Fact]
    public async Task ListRoles_Filters_Out_Above_Actor()
    {
        // CEO Root sətrini görməməlidir — «GÖRMƏK = SƏLAHİYYƏTİN OLMASI».
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManagePositions, PermissionEffect.Grant, GrantedBy: ceo.Id));
        var repo = new StubPositions();
        repo.Positions.Add(Position.CreateSystemRole(SystemRole.Root));
        repo.Positions.Add(Position.CreateSystemRole(SystemRole.HrAdmin));
        var uc = new PositionManagementUseCase(repo, new FixedClock(T0), new RecordingAudit());
        var list = await uc.ListRolesAsync(Tenant, ceo);
        Assert.All(list, r => Assert.NotEqual(SystemRole.Root, r.Position.EffectiveSystemRole));
    }

    private static PositionManagementUseCase MakeUc(Employee? _ = null) =>
        new(new StubPositions(), new FixedClock(T0), new RecordingAudit());

    private sealed class StubPositions : IPositionRepository
    {
        public List<Position> Positions { get; } = new();
        public Task<Position?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Positions.Find(p => p.Id == id));
        public Task<Position?> GetByCodeAsync(Guid? t, string code, CancellationToken ct = default) =>
            Task.FromResult(Positions.Find(p => p.Code == code.ToUpperInvariant()));
        public Task<IReadOnlyList<Position>> ListForTenantAsync(Guid t, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Position>>(Positions);
        public Task SaveAsync(Position p, CancellationToken ct = default)
        {
            var idx = Positions.FindIndex(x => x.Id == p.Id);
            if (idx >= 0) Positions[idx] = p; else Positions.Add(p);
            return Task.CompletedTask;
        }
    }
}
