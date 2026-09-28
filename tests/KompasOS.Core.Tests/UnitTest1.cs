using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC Faza 2 — RBAC və 64 permission-flag testləri.
/// Testlər SPEC-in "İCAD ETMƏ" qırmızı xəttini müdafiə edir: cərgə sayı, adlar, hardlock-lar.
/// </summary>
public class PermissionCatalogTests
{
    [Fact]
    public void All64FlagsExist()
    {
        // 66 — `can_use_branch_chat` (filiallar arası söhbət) və `can_view_chat_archive`
        // (Söhbət Arxivi, ROOT_ONLY) əlavə olundu.
        // 69 — KPI xalları və hədiyyələr: `can_approve_sales_points`, `can_manage_rewards`,
        // `can_fulfil_rewards` (2026-09-28).
        Assert.Equal(69, PermissionCatalog.All.Count);
        Assert.Equal(69, System.Enum.GetValues<Permission>().Length);
    }

    [Fact]
    public void Exactly8RootOnlyFlags()
    {
        // 9 — `can_view_chat_archive` əlavə olundu: arxiv bütün görünürlük qaydalarından
        // kənara çıxdığı üçün paylanabilən ola bilməz.
        Assert.Equal(9, PermissionCatalog.RootOnlyPermissions.Count);
    }

    [Fact]
    public void RootOnlyFlagsAreExpected()
    {
        var expected = new[]
        {
            Permission.CanManageBreakGlass,
            Permission.CanManageLicense,
            Permission.CanManagePermissions,
            Permission.CanManagePlugins,
            Permission.CanManageSystemLimits,
            Permission.CanManageTelegramConfig,
            Permission.CanManageWebhooks,
            Permission.CanSwitchDb,
            // Söhbət Arxivi bütün gündəlik görünürlük qaydalarından kənara çıxır (filial C
            // adi ekranda A↔B söhbətini görmür, arxivdə isə hər şey açıqdır). Paylanabilən
            // olsaydı, «görmək = icazəyə malik olmaq» prinsipində dəlik açardı.
            Permission.CanViewChatArchive,
        };
        Assert.Equal(expected.OrderBy(x => x), PermissionCatalog.RootOnlyPermissions.OrderBy(x => x));
    }

    [Fact]
    public void DbKeysAreUnique()
    {
        var keys = PermissionCatalog.All.Select(p => p.DbKey).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void DbKeysStartWithCanUnderscore()
    {
        Assert.All(PermissionCatalog.All, p => Assert.StartsWith("can_", p.DbKey));
    }

    [Fact]
    public void ByPermissionCoversAllEnumValues()
    {
        foreach (var p in System.Enum.GetValues<Permission>())
        {
            Assert.True(PermissionCatalog.ByPermission.ContainsKey(p), $"Missing catalog entry: {p}");
        }
    }

    [Fact]
    public void RoundtripEnumDbKey()
    {
        foreach (var p in System.Enum.GetValues<Permission>())
        {
            var key = PermissionCatalog.DbKey(p);
            Assert.Equal(p, PermissionCatalog.FromDbKey(key));
        }
    }
}

public class RoleGuardTests
{
    [Theory]
    [InlineData(SystemRole.Root, SystemRole.Ceo, true)]
    [InlineData(SystemRole.Root, SystemRole.Admin, true)]
    [InlineData(SystemRole.Ceo, SystemRole.Admin, true)]
    [InlineData(SystemRole.Admin, SystemRole.HrAdmin, true)]
    [InlineData(SystemRole.HrAdmin, SystemRole.Seller, true)]
    [InlineData(SystemRole.Ceo, SystemRole.Root, false)]   // aşağı → yuxarı: qadağan
    [InlineData(SystemRole.Admin, SystemRole.Ceo, false)]
    [InlineData(SystemRole.Root, SystemRole.Root, false)]  // bərabər pillə: qadağan
    [InlineData(SystemRole.Ceo, SystemRole.Ceo, false)]
    [InlineData(SystemRole.Admin, SystemRole.Admin, false)]
    [InlineData(SystemRole.HrAdmin, SystemRole.HrAdmin, false)]
    public void CanActOn_StrictHierarchy(SystemRole actor, SystemRole target, bool expected)
    {
        Assert.Equal(expected, RoleGuard.CanActOn(actor, target));
    }

    [Fact]
    public void IsSelfEscalation_DetectsSameId()
    {
        var id = Guid.NewGuid();
        Assert.True(RoleGuard.IsSelfEscalation(id, id));
        Assert.False(RoleGuard.IsSelfEscalation(id, Guid.NewGuid()));
    }
}

public class PermissionGuardTests
{
    private static readonly Guid RootId = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CeoId = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid AdminId = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid HrId = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid CameraId = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid SmId = new("66666666-6666-6666-6666-666666666666");

    [Fact]
    public void Root_CanGrant_NormalFlag_ToCeo()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.Ceo, CeoId, Permission.CanExportReports);
        Assert.True(d.IsAllowed);
    }

    [Fact]
    public void Ceo_CannotGrant_ToRoot_Hierarchy()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Ceo, CeoId, SystemRole.Root, RootId, Permission.CanExportReports);
        Assert.False(d.IsAllowed);
        Assert.Equal("Hierarchy", d.ReasonCode);
    }

    [Fact]
    public void SameTier_CannotGrant()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Admin, AdminId, SystemRole.Admin, HrId, Permission.CanExportReports);
        Assert.False(d.IsAllowed);
        Assert.Equal("Hierarchy", d.ReasonCode);
    }

    [Fact]
    public void SelfEscalation_Blocked()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.Root, RootId, Permission.CanExportReports);
        Assert.False(d.IsAllowed);
        Assert.Equal("SelfEscalation", d.ReasonCode);
    }

    [Fact]
    public void Ceo_CannotGrant_RootOnly_Flag()
    {
        // CEO Admin-ə can_switch_db verməyə cəhd
        var d = PermissionGuard.CanGrant(SystemRole.Ceo, CeoId, SystemRole.Admin, AdminId, Permission.CanSwitchDb);
        Assert.False(d.IsAllowed);
        Assert.Equal("RootOnly", d.ReasonCode);
    }

    [Fact]
    public void Root_CannotGrant_RootOnly_ToCeo_TargetHardlock()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.Ceo, CeoId, Permission.CanManageSystemLimits);
        Assert.False(d.IsAllowed);
        Assert.Equal("RootOnlyTarget", d.ReasonCode);
    }

    [Fact]
    public void Root_CannotGrant_RootCeo_ToAdmin_TargetHardlock()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.Admin, AdminId, Permission.CanConfigureExecutiveDigest);
        Assert.False(d.IsAllowed);
        Assert.Equal("RootCeoTarget", d.ReasonCode);
    }

    [Fact]
    public void CameraOnly_CannotGoTo_StoreManager()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.StoreManager, SmId, Permission.CanVerifyReturns);
        Assert.False(d.IsAllowed);
        // K-05: magaza-pilleli redd indi "AntiFraud" sebeb kodu ile qayidir.
        Assert.Equal("AntiFraud", d.ReasonCode);
    }

    [Fact]
    public void CameraOnly_CannotGoTo_Seller()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.Seller, SmId, Permission.CanIssueFines);
        Assert.False(d.IsAllowed);
        // K-05: magaza-pilleli redd indi "AntiFraud" sebeb kodu ile qayidir.
        Assert.Equal("AntiFraud", d.ReasonCode);
    }

    [Fact]
    public void CameraOnly_AllowedTo_CameraOperator()
    {
        var d = PermissionGuard.CanGrant(SystemRole.Root, RootId, SystemRole.CameraOperator, CameraId, Permission.CanVerifyReturns);
        Assert.True(d.IsAllowed);
    }

    [Fact]
    public void Admin_CannotGrant_ANotDefaultFlag()
    {
        // can_manage_backups → RootCeo hardlock; Admin verə bilməz.
        var d = PermissionGuard.CanGrant(SystemRole.Admin, AdminId, SystemRole.HrAdmin, HrId, Permission.CanManageBackups);
        Assert.False(d.IsAllowed);
        Assert.Equal("RootCeo", d.ReasonCode);
    }

    [Fact]
    public void SellerDefaults_ContainOnlyOne()
    {
        // ÜÇ flag: hadisə bildirişi + filiallar arası söhbət + texniki dəstək.
        //
        // Satıcının defolt dəsti QƏSDƏN dardır (SPEC «İCAD ETMƏ» qırmızı xətti), ona görə
        // hər əlavə burada AÇIQ sadalanır. `can_use_branch_chat` filialların bir-biri ilə
        // yazışması üçündür — satıcı olmadan funksiyanın mənası qalmır; anti-fraud vəzifə
        // ayrılığına toxunmur, çünki yazışma nə cərimə yaradır, nə qayıdış təsdiqləyir.
        //
        // `can_contact_support` (əlavə olundu 2026-09-22, real iş günü ssenarisindən sonra):
        // kanalın öz tərifi «İşçi → hazırlayıcı»dır, lakin defolt rollar yalnız
        // Root/CEO/Admin/HR idi — yəni nasazlığı GÖRƏN yeganə adam, kiosk terminalında
        // dayanan satıcı, onu bildirə bilmirdi. Ölçüldü: `SendAsync` → `Denied`.
        // Bu flag anti-fraud DEYİL və hardlock daşımır. Dəstək NÖVBƏSİNƏ baxmaq isə AYRI
        // flag-dir (`can_view_technical_support`, hardlock 3, defolt yalnız Root) və ona
        // TOXUNULMADI — yazmaq ilə oxumaq fərqli səlahiyyətlərdir.
        // DB cütlüyü: `installer/migrations/024-store-tier-can-contact-support.sql`.
        var sellerDefaults = PermissionCatalog.DefaultsByRole[SystemRole.Seller];
        Assert.Equal(3, sellerDefaults.Count);
        Assert.Contains(Permission.CanReportIncident, sellerDefaults);
        Assert.Contains(Permission.CanUseBranchChat, sellerDefaults);
        Assert.Contains(Permission.CanContactSupport, sellerDefaults);

        // Dəstək NÖVBƏSİ hələ də bağlıdır — yazan oxuyan deyil.
        Assert.DoesNotContain(Permission.CanViewTechnicalSupport, sellerDefaults);
    }

    [Fact]
    public void StoreManagerAndSellerDefaults_ExcludeAllCameraOnly()
    {
        // Kamera-only semantik: SM/Seller BU FLAG-LƏRİ heç vaxt tuta bilməz (SEC-001 dual-control).
        // Digər rollar (Root/CEO/Admin/HR_Admin) tuta bilər — bu, aşağıdakı Publish flag-i kimi.
        var sm = PermissionCatalog.DefaultsByRole[SystemRole.StoreManager];
        var seller = PermissionCatalog.DefaultsByRole[SystemRole.Seller];
        foreach (var cameraFlag in PermissionCatalog.CameraOnlyPermissions)
        {
            Assert.DoesNotContain(cameraFlag, sm);
            Assert.DoesNotContain(cameraFlag, seller);
        }
    }
}
