using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>
/// Sahibin qərarı (2026-09-27): «texniki dəstək və filiallar arası söhbət flag olaraq verilsin,
/// hansı rollara veriləcəyini biz təyin edək». Sistem vəzifəsinin matrisi oxu-yönlü qalır,
/// yalnız bu iki flag açılıb-bağlana bilir — həm ekranda, həm use-case-də (eyni metod).
/// </summary>
public class RoleAdjustableChatFlagsTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");

    // ───────────────────────── kataloq ─────────────────────────

    [Fact]
    public void Only_the_chat_and_kpi_reward_flags_are_adjustable_on_system_roles()
    {
        var adjustable = PermissionCatalog.All
            .Where(d => PermissionCatalog.IsAdjustableOnSystemRoles(d.Permission))
            .Select(d => d.Permission)
            .OrderBy(p => p)
            .ToArray();

        // KPI/hədiyyə flag-ləri (2026-09-28): «Root təyin edə bilsin kim təsdiqləyəcək, kim
        // hədiyyə əlavə edəcək». Hər birinin domendə öz-özünə qadağası var.
        Assert.Equal(new[]
        {
            Permission.CanContactSupport, Permission.CanUseBranchChat,
            Permission.CanApproveSalesPoints, Permission.CanManageRewards, Permission.CanFulfilRewards,
        }.OrderBy(p => p), adjustable);
    }

    [Fact]
    public async Task Ceo_gives_reward_fulfilment_to_the_hr_role()
    {
        // Sahibin nümunəsi: «CEO-ya və ya kim bu hədiyyə sistemi ilə məşğuldursa» — Root/CEO
        // hədiyyə icrasını sistem rolunun özünə verə bilməlidir, hər işçiyə ayrıca yox.
        var ceo = Ceo();
        var hr = TenantSystemRole(SystemRole.HrAdmin, "HR_ADMIN");
        var (uc, repo, audit) = Build(hr);

        await uc.GrantFlagAsync(Tenant, ceo, hr.Id, Permission.CanFulfilRewards, hr.Id);

        Assert.True(repo.Positions.Single(p => p.Id == hr.Id).HasFlag(Permission.CanFulfilRewards));
        Assert.Contains(("position.flag_granted", ceo.Id), audit.Entries);
    }

    [Fact]
    public void Refusal_message_lists_every_adjustable_flag_by_name()
    {
        // Mətn kataloqdan qurulur — yeni flag əlavə olunanda köhnə «yalnız iki söhbət» sətri qalmasın.
        var names = PermissionCatalog.AdjustableOnSystemRolesNames();
        foreach (var d in PermissionCatalog.All.Where(d => PermissionCatalog.IsAdjustableOnSystemRoles(d.Permission)))
            Assert.Contains($"«{d.DescriptionAz}»", names);
    }

    [Fact]
    public void Adjustable_flags_carry_no_segregation_or_hardlock_meaning()
    {
        // Siyahıya düşən flag vəzifə ayrılığına toxunmamalıdır — əks halda sistem rolunun
        // tərifini dəyişmək struktur zəmanəti (CLAUDE.md §5) yan keçmək olardı.
        foreach (var d in PermissionCatalog.All.Where(d => PermissionCatalog.IsAdjustableOnSystemRoles(d.Permission)))
        {
            Assert.Equal(HardlockLevel.None, d.Hardlock);
            Assert.False(d.IsAntiFraud, d.DbKey);
            Assert.False(d.IsCameraOnly, d.DbKey);
            Assert.False(d.ExcludesCameraRole, d.DbKey);
        }
    }

    // ───────────────────────── vəzifə qaydası ─────────────────────────

    [Fact]
    public void Tenant_copy_of_a_system_role_allows_only_chat_flags()
    {
        var seller = TenantSystemRole(SystemRole.Seller, "SATICI");

        Assert.True(seller.AllowsFlagChange(Permission.CanContactSupport));
        Assert.True(seller.AllowsFlagChange(Permission.CanUseBranchChat));
        Assert.False(seller.AllowsFlagChange(Permission.CanExportReports));
        Assert.False(seller.AllowsFlagChange(Permission.CanManageBackups));
    }

    [Fact]
    public void Shared_system_template_allows_nothing()
    {
        // Şablon bütün şirkətlərin mənbəyidir — bir şirkətin qərarı başqalarına sızmamalıdır.
        var template = Position.CreateSystemRole(SystemRole.Seller);

        Assert.Null(template.TenantId);
        Assert.All(PermissionCatalog.All, d => Assert.False(template.AllowsFlagChange(d.Permission), d.DbKey));
    }

    [Fact]
    public void Custom_role_allows_every_flag_at_this_layer()
    {
        // Custom rolun struktur qadağaları sonrakı qatdadır (Grant → PermissionGuard);
        // bu metod yalnız «sistem rolunun tərifi» qaydasıdır.
        var custom = new Position(Guid.NewGuid(), "REGION_LEAD", "Bölgə Lideri", SystemRole.HrAdmin, tenantId: Tenant);

        Assert.All(PermissionCatalog.All, d => Assert.True(custom.AllowsFlagChange(d.Permission), d.DbKey));
    }

    // ───────────────────────── use-case ─────────────────────────

    [Fact]
    public async Task Ceo_revokes_branch_chat_from_sellers()
    {
        var ceo = Ceo();
        var seller = TenantSystemRole(SystemRole.Seller, "SATICI");
        seller.RestoreGrantedFlag(Permission.CanUseBranchChat);
        var (uc, repo, audit) = Build(seller);

        await uc.RevokeFlagAsync(Tenant, ceo, seller.Id, Permission.CanUseBranchChat);

        Assert.False(repo.Positions.Single(p => p.Id == seller.Id).HasFlag(Permission.CanUseBranchChat));
        Assert.Equal(1, repo.SaveCount);
        Assert.Contains(("position.flag_revoked", ceo.Id), audit.Entries);
    }

    [Fact]
    public async Task Ceo_grants_tech_support_to_camera_operators()
    {
        // Kamera nəzarətçisinin defoltunda texniki dəstək YOXDUR — rəhbər açıq verə bilməlidir.
        var ceo = Ceo();
        var camera = TenantSystemRole(SystemRole.CameraOperator, "KAMERA_NEZARETCISI", isCameraType: true);
        var (uc, repo, audit) = Build(camera);

        await uc.GrantFlagAsync(Tenant, ceo, camera.Id, Permission.CanContactSupport, camera.Id);

        Assert.True(repo.Positions.Single(p => p.Id == camera.Id).HasFlag(Permission.CanContactSupport));
        Assert.Contains(("position.flag_granted", ceo.Id), audit.Entries);
    }

    [Fact]
    public async Task Other_flags_on_a_system_role_are_refused_and_nothing_is_saved()
    {
        var ceo = Ceo();
        var seller = TenantSystemRole(SystemRole.Seller, "SATICI");
        var (uc, repo, audit) = Build(seller);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.GrantFlagAsync(Tenant, ceo, seller.Id, Permission.CanExportReports, seller.Id));

        Assert.Contains("Texniki dəstəklə əlaqə", ex.Message);
        Assert.Equal(0, repo.SaveCount);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Revoking_a_defining_flag_of_a_system_role_is_refused()
    {
        var ceo = Ceo();
        var manager = TenantSystemRole(SystemRole.StoreManager, "MAGAZA_MENECERI");
        manager.RestoreGrantedFlag(Permission.CanFillDailyAttendance);
        var (uc, repo, _) = Build(manager);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.RevokeFlagAsync(Tenant, ceo, manager.Id, Permission.CanFillDailyAttendance));

        Assert.True(manager.HasFlag(Permission.CanFillDailyAttendance));
        Assert.Equal(0, repo.SaveCount);
    }

    [Fact]
    public async Task Shared_template_is_refused_even_for_chat_flags()
    {
        var ceo = Ceo();
        var template = Position.CreateSystemRole(SystemRole.Seller);
        var (uc, repo, _) = Build(template);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.GrantFlagAsync(Tenant, ceo, template.Id, Permission.CanContactSupport, template.Id));

        Assert.Contains("şablon", ex.Message);
        Assert.Equal(0, repo.SaveCount);
    }

    [Fact]
    public async Task Hierarchy_still_applies_ceo_cannot_edit_the_ceo_role()
    {
        // Söhbət istisnası iyerarxiyanı yumşaltmır: CEO öz pilləsinə toxuna bilməz.
        var ceo = Ceo();
        var ceoRole = TenantSystemRole(SystemRole.Ceo, "CEO");
        ceoRole.RestoreGrantedFlag(Permission.CanUseBranchChat);
        var (uc, repo, _) = Build(ceoRole);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.RevokeFlagAsync(Tenant, ceo, ceoRole.Id, Permission.CanUseBranchChat));
        Assert.Equal(0, repo.SaveCount);
    }

    [Fact]
    public async Task Custom_roles_keep_full_editing()
    {
        var ceo = Ceo();
        var custom = new Position(Guid.NewGuid(), "REGION_LEAD", "Bölgə Lideri", SystemRole.HrAdmin, tenantId: Tenant);
        var (uc, repo, _) = Build(custom);

        await uc.GrantFlagAsync(Tenant, ceo, custom.Id, Permission.CanExportReports, custom.Id);

        Assert.True(repo.Positions.Single().HasFlag(Permission.CanExportReports));
    }

    [Fact]
    public async Task Audit_row_names_the_role_and_the_flag()
    {
        // Canlı yoxlama (2026-09-27): jurnalda yalnız «position.flag_revoked» görünürdü —
        // hansı rolun hansı icazəsi olduğu yox idi. İndi hədəf və səbəb yazılır.
        var ceo = Ceo();
        var seller = TenantSystemRole(SystemRole.Seller, "SATICI");
        seller.RestoreGrantedFlag(Permission.CanUseBranchChat);
        var repo = new StubPositions();
        repo.Positions.Add(seller);
        var audit = new DetailAudit();
        var uc = new PositionManagementUseCase(repo, new FixedClock(T0), audit);

        await uc.RevokeFlagAsync(Tenant, ceo, seller.Id, Permission.CanUseBranchChat);
        await uc.GrantFlagAsync(Tenant, ceo, seller.Id, Permission.CanContactSupport, seller.Id);

        Assert.Equal(
            new[]
            {
                ("position.flag_revoked", (Guid?)ceo.Id, (Guid?)seller.Id, (string?)"SATICI: can_use_branch_chat"),
                ("position.flag_granted", (Guid?)ceo.Id, (Guid?)seller.Id, (string?)"SATICI: can_contact_support"),
            },
            audit.Rows);
    }

    [Fact]
    public async Task Role_without_position_management_permission_is_refused_first()
    {
        var admin = MakeEmployee(SystemRole.Admin);
        var seller = TenantSystemRole(SystemRole.Seller, "SATICI");
        var (uc, repo, _) = Build(seller);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.GrantFlagAsync(Tenant, admin, seller.Id, Permission.CanContactSupport, seller.Id));
        Assert.Equal(0, repo.SaveCount);
    }

    // ───────────────────────── köməkçilər ─────────────────────────

    private static Employee Ceo()
    {
        var ceo = MakeEmployee(SystemRole.Ceo);
        ceo.ApplyOverride(new PermissionOverride(Permission.CanManagePositions, PermissionEffect.Grant, GrantedBy: ceo.Id));
        return ceo;
    }

    /// <summary>Şirkətin öz nüsxəsi — canlı bazada olduğu kimi <c>is_system = true</c>, <c>tenant_id</c> dolu.</summary>
    private static Position TenantSystemRole(SystemRole role, string code, bool isCameraType = false) => new(
        id: Guid.NewGuid(),
        code: code,
        nameAz: code,
        effectiveSystemRole: role,
        tenantId: Tenant,
        isSystem: true,
        isCameraType: isCameraType,
        isStoreTier: role is SystemRole.StoreManager or SystemRole.Seller);

    private static (PositionManagementUseCase Uc, StubPositions Repo, RecordingAudit Audit) Build(Position target)
    {
        var repo = new StubPositions();
        repo.Positions.Add(target);
        var audit = new RecordingAudit();
        return (new PositionManagementUseCase(repo, new FixedClock(T0), audit), repo, audit);
    }

    /// <summary>Yalnız detallı overload-u qeyd edir — qısa imzaya düşən yazı burada görünməz.</summary>
    private sealed class DetailAudit : IAuditLog
    {
        public List<(string Action, Guid? Actor, Guid? Entity, string? Reason)> Rows { get; } = new();

        [Obsolete("test")]
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope,
            Guid? entityId, string? reason, CancellationToken cancellationToken = default)
        {
            Rows.Add((action, subjectId, entityId, reason));
            return Task.CompletedTask;
        }
    }

    private sealed class StubPositions : IPositionRepository
    {
        public List<Position> Positions { get; } = new();
        public int SaveCount { get; private set; }
        public Task<Position?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Positions.Find(p => p.Id == id));
        public Task<Position?> GetByCodeAsync(Guid? t, string code, CancellationToken ct = default) =>
            Task.FromResult(Positions.Find(p => p.Code == code.ToUpperInvariant()));
        public Task<IReadOnlyList<Position>> ListForTenantAsync(Guid t, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Position>>(Positions);
        public Task SaveAsync(Position p, CancellationToken ct = default)
        {
            SaveCount++;
            var idx = Positions.FindIndex(x => x.Id == p.Id);
            if (idx >= 0) Positions[idx] = p; else Positions.Add(p);
            return Task.CompletedTask;
        }
    }
}
