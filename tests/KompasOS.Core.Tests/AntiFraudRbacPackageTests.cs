using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// ANTİ-FRAUD / RBAC paketi — Y-01, Y-02, Y-03, Y-04, Y-09, Y-35.
///
/// <para>
/// Hər blok BİR tapıntının qapısını kilidləyir. Testlər «düzəliş işləyir» deyil,
/// <b>«qapı silinərsə sınır»</b> prinsipi ilə yazılıb — hər birinin yanında hansı sətrin
/// silinməsinin onu sındırdığı yazılıb.
/// </para>
/// </summary>
public class AntiFraudRbacPackageTests
{
    private static readonly Guid RootId = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CeoId = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid AdminId = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid HrId = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid CameraId = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid ManagerId = new("66666666-6666-6666-6666-666666666666");

    private static EffectivePermissionSet Defaults(SystemRole role)
        => EffectivePermissionSet.FromRoleDefaults(role);

    private static EffectivePermissionSet With(
        SystemRole role, Permission[]? granted = null, Permission[]? denied = null)
        => EffectivePermissionSet.Create(
            role,
            new HashSet<Permission>(granted ?? Array.Empty<Permission>()),
            new HashSet<Permission>(denied ?? Array.Empty<Permission>()));

    // ═══════════════════════════ Y-01 — rol iyerarxiyası ═══════════════════════════ //

    /// <summary>
    /// SPEC 2.1 / Python <c>_DEFAULT_PRIORITIES</c> / canlı <c>positions.priority</c> (0..4).
    /// Üç mənbə də EYNİ cədvəli deyir; bu test onu C# tərəfdə kilidləyir.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root, RolePriority.Root)]
    [InlineData(SystemRole.Ceo, RolePriority.Executive)]
    [InlineData(SystemRole.Admin, RolePriority.Admin)]
    [InlineData(SystemRole.HrAdmin, RolePriority.Operational)]
    [InlineData(SystemRole.StoreManager, RolePriority.Operational)]
    [InlineData(SystemRole.CameraOperator, RolePriority.Operational)]
    [InlineData(SystemRole.Seller, RolePriority.Staff)]
    public void Y01_Role_Priority_Table_Matches_The_Spec(SystemRole role, int expected)
        => Assert.Equal(expected, RolePriority.Of(role));

    /// <summary>
    /// <b>Y-01-in mərkəzi qaydası.</b> Bu test sınsa, Mağaza Meneceri kamera operatorunu
    /// deaktiv edə, icazəsini geri ala bilir — yəni cəriməni yazan tərəf mağaza rəhbərliyindən
    /// müstəqil olmaqdan çıxır və bütün anti-fraud divarı struktur olaraq yıxılır.
    /// <para>Sabotaj: <c>RoleGuard.CanActOn</c>-u <c>(int)actor &lt; (int)target</c>-ə qaytar.</para>
    /// </summary>
    [Fact]
    public void Y01_Store_Manager_Cannot_Act_On_The_Camera_Operator()
    {
        Assert.False(RoleGuard.CanActOn(SystemRole.StoreManager, SystemRole.CameraOperator));
        Assert.False(RoleGuard.CanActOn(SystemRole.CameraOperator, SystemRole.StoreManager));
    }

    /// <summary>Operativ pillənin ÜÇ rolu bir-birinə heç bir istiqamətdə toxuna bilməz.</summary>
    [Theory]
    [InlineData(SystemRole.HrAdmin, SystemRole.StoreManager)]
    [InlineData(SystemRole.HrAdmin, SystemRole.CameraOperator)]
    [InlineData(SystemRole.StoreManager, SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager, SystemRole.CameraOperator)]
    [InlineData(SystemRole.CameraOperator, SystemRole.HrAdmin)]
    [InlineData(SystemRole.CameraOperator, SystemRole.StoreManager)]
    public void Y01_Operational_Tier_Is_Flat(SystemRole actor, SystemRole target)
        => Assert.False(RoleGuard.CanActOn(actor, target));

    /// <summary>Yuxarı pillələrin ladder-i pozulmamalıdır (düzəliş həddindən artıq bağlamasın).</summary>
    [Theory]
    [InlineData(SystemRole.Root, SystemRole.Ceo)]
    [InlineData(SystemRole.Root, SystemRole.CameraOperator)]
    [InlineData(SystemRole.Ceo, SystemRole.Admin)]
    [InlineData(SystemRole.Admin, SystemRole.StoreManager)]
    [InlineData(SystemRole.Admin, SystemRole.CameraOperator)]
    [InlineData(SystemRole.HrAdmin, SystemRole.Seller)]
    [InlineData(SystemRole.StoreManager, SystemRole.Seller)]
    public void Y01_Real_Hierarchy_Still_Works(SystemRole actor, SystemRole target)
        => Assert.True(RoleGuard.CanActOn(actor, target));

    /// <summary>
    /// İKİNCİ QAPI: <c>Position.AssertMayBeEditedBy</c> öz müqayisəsini işlədir.
    /// <c>RoleGuard</c> düzəlib <c>Position</c> düzəlməsəydi, hücum yolu açıq qalardı —
    /// Mağaza Meneceri kamera operatoru rolunun flag dəstinə toxunardı.
    /// </summary>
    [Fact]
    public void Y01_Position_Hierarchy_Uses_The_Same_Tier_Table()
    {
        var manager = Position.CreateSystemRole(SystemRole.StoreManager);
        var camera = Position.CreateSystemRole(SystemRole.CameraOperator);

        Assert.False(manager.Outranks(camera));
        Assert.Throws<UnauthorizedAccessException>(() => camera.AssertMayBeEditedBy(manager));
    }

    // ═══════════════════════ Y-02 — delegasiya effektiv icazəyə baxır ═══════════════════════ //

    /// <summary>
    /// Fərdi <c>DENY</c> almış HR Admin flag-i BAŞQASINA verə bilməməlidir. Əvvəl aktor tərəfi
    /// yalnız statik <c>DefaultRoles</c>-a baxırdı, ona görə DENY görünmürdü.
    /// <para>Sabotaj: <c>PermissionGuard</c>-dakı <c>FlagNotOwned</c> blokunu sil.</para>
    /// </summary>
    [Fact]
    public void Y02_Individually_Denied_Actor_Cannot_Delegate_The_Flag()
    {
        var actor = With(SystemRole.HrAdmin,
            granted: new[] { Permission.CanControlUserPermissions },
            denied: new[] { Permission.CanManageShifts });

        var d = PermissionGuard.CanGrant(
            SystemRole.HrAdmin, HrId, SystemRole.Seller, ManagerId,
            Permission.CanManageShifts, actor);

        Assert.False(d.IsAllowed);
        Assert.Equal("FlagNotOwned", d.ReasonCode);
    }

    /// <summary>
    /// Əks istiqamət: fərdi <c>GRANT</c> almış aktorun QANUNİ delegasiyası rədd edilməməlidir.
    /// Köhnə kod bunu da səhv edirdi — statik kataloqda olmayan flag üçün «NotInDefaults».
    /// </summary>
    [Fact]
    public void Y02_Individually_Granted_Actor_Can_Delegate_The_Flag()
    {
        // `can_manage_drive_connection` HR Admin-in rol-defoltunda YOXDUR (Root/CEO).
        Assert.False(PermissionGuard.HasDefault(SystemRole.HrAdmin, Permission.CanManageDriveConnection));

        var actor = With(SystemRole.HrAdmin, granted: new[]
        {
            Permission.CanControlUserPermissions,
            Permission.CanManageDriveConnection,
        });

        var d = PermissionGuard.CanGrant(
            SystemRole.HrAdmin, HrId, SystemRole.Seller, ManagerId,
            Permission.CanManageDriveConnection, actor);

        Assert.True(d.IsAllowed, d.ReasonCode + ": " + d.Message);
    }

    /// <summary>Root bu qaydadan azaddır (Python: <c>if actor_role is ROOT: return</c>).</summary>
    [Fact]
    public void Y02_Root_Is_Exempt_From_The_Ownership_Rule()
    {
        var d = PermissionGuard.CanGrant(
            SystemRole.Root, RootId, SystemRole.Seller, ManagerId,
            Permission.CanReportIncident, Defaults(SystemRole.Root));

        Assert.True(d.IsAllowed, d.ReasonCode);
    }

    /// <summary>Prioritet qaydası: DENY &gt; GRANT &gt; rol-defolt (üç dəfə səhv edilmiş yer).</summary>
    [Fact]
    public void Y02_Deny_Beats_Grant_And_Grant_Beats_Role_Default()
    {
        var set = With(SystemRole.HrAdmin,
            granted: new[] { Permission.CanManageDriveConnection, Permission.CanExportReports },
            denied: new[] { Permission.CanExportReports });

        Assert.True(set.Has(Permission.CanManageDriveConnection));      // GRANT > rol-defolt
        Assert.False(set.Has(Permission.CanExportReports));             // DENY > GRANT
        Assert.True(set.Has(Permission.CanApproveShiftSwap));           // rol-defolt
        Assert.False(set.Has(Permission.CanSwitchDb));                  // heç biri
    }

    /// <summary>
    /// Anti-fraud hardlock effektiv icazənin ÜSTÜNDƏDİR: mağaza-pilləli aktorda anti-fraud
    /// flag fərdi GRANT ilə də aktiv ola bilməz (CLAUDE.md qırmızı xətti).
    /// </summary>
    [Fact]
    public void Y02_Anti_Fraud_Flag_Never_Becomes_Effective_For_Store_Tier()
    {
        var manager = With(SystemRole.StoreManager, granted: new[]
        {
            Permission.CanVerifyReturns,
            Permission.CanOverrideReturnTime,
            Permission.CanIssueFines,
        });

        Assert.False(manager.Has(Permission.CanVerifyReturns));
        Assert.False(manager.Has(Permission.CanOverrideReturnTime));
        Assert.False(manager.Has(Permission.CanIssueFines));
    }

    // ═══════════════════ Y-03 — can_control_user_permissions ═══════════════════ //

    /// <summary>
    /// Flag-i olmayan aktor başqasının icazələrinə toxuna bilməz (Python
    /// <c>_assert_actor_may_manage_permissions</c> / <c>MISSING_CONTROL_FLAG</c>).
    /// <para>Sabotaj: <c>CheckStructuralGates</c>-dəki <c>MissingControlFlag</c> blokunu sil.</para>
    /// </summary>
    [Fact]
    public void Y03_Actor_Without_The_Control_Flag_Is_Rejected()
    {
        var actor = With(SystemRole.HrAdmin); // rol-defoltunda bu flag YOXDUR
        Assert.False(actor.Has(Permission.CanControlUserPermissions));

        var d = PermissionGuard.CanGrant(
            SystemRole.HrAdmin, HrId, SystemRole.Seller, ManagerId,
            Permission.CanApproveShiftSwap, actor);

        Assert.False(d.IsAllowed);
        Assert.Equal("MissingControlFlag", d.ReasonCode);
    }

    /// <summary>Fərdi DENY ilə flag-i alınmış Admin də rədd edilir — statik rol kifayət deyil.</summary>
    [Fact]
    public void Y03_Admin_With_A_Deny_On_The_Control_Flag_Is_Rejected()
    {
        var actor = With(SystemRole.Admin, denied: new[] { Permission.CanControlUserPermissions });

        var d = PermissionGuard.CanGrant(
            SystemRole.Admin, AdminId, SystemRole.HrAdmin, HrId,
            Permission.CanExportReports, actor);

        Assert.False(d.IsAllowed);
        Assert.Equal("MissingControlFlag", d.ReasonCode);
    }

    /// <summary>Root və CEO istisnadır (Python-da da belədir) — əks halda ilk quraşdırma kilidlənərdi.</summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    public void Y03_Root_And_Ceo_Are_Exempt(SystemRole role)
    {
        var actorId = role == SystemRole.Root ? RootId : CeoId;
        var actor = With(role, denied: new[] { Permission.CanControlUserPermissions });

        var d = PermissionGuard.CanGrant(
            role, actorId, SystemRole.Seller, ManagerId, Permission.CanReportIncident, actor);

        Assert.True(d.IsAllowed, d.ReasonCode + ": " + d.Message);
    }

    /// <summary>Qayda GERİ ALMADA da işləyir — Python <c>assert_allowed</c> hər iki effektə tətbiq edir.</summary>
    [Fact]
    public void Y03_The_Control_Flag_Rule_Also_Applies_To_Revoke()
    {
        var actor = With(SystemRole.HrAdmin);

        var d = PermissionGuard.CanRevoke(
            SystemRole.HrAdmin, HrId, SystemRole.Seller, ManagerId,
            Permission.CanReportIncident, actor);

        Assert.False(d.IsAllowed);
        Assert.Equal("MissingControlFlag", d.ReasonCode);
    }

    // ═══════════════════════ Y-09 — Grant/Revoke asimmetriyası ═══════════════════════ //

    /// <summary>
    /// <b>Y-09-un mərkəzi qaydası.</b> Admin ROOT_ONLY flag üçün DENY sətri yaza bilməməlidir —
    /// əks halda Root olmayan aktor ROOT_ONLY flag-in vəziyyətini dəyişir (deadlock vektoru).
    /// <para>Sabotaj: <c>CanRevoke</c>-dakı <c>CheckActorHardlock</c> çağırışını sil.</para>
    /// </summary>
    [Fact]
    public void Y09_Admin_Cannot_Revoke_A_Root_Only_Flag()
    {
        var actor = With(SystemRole.Admin);
        Assert.Equal(HardlockLevel.RootOnly, PermissionCatalog.HardlockOf(Permission.CanManageBreakGlass));

        var d = PermissionGuard.CanRevoke(
            SystemRole.Admin, AdminId, SystemRole.HrAdmin, HrId,
            Permission.CanManageBreakGlass, actor);

        Assert.False(d.IsAllowed);
        Assert.Equal("RootOnly", d.ReasonCode);
    }

    /// <summary>CEO də ROOT_ONLY flag-ə toxuna bilməz (hardlock-un öz mənası).</summary>
    [Fact]
    public void Y09_Ceo_Cannot_Revoke_A_Root_Only_Flag()
    {
        var d = PermissionGuard.CanRevoke(
            SystemRole.Ceo, CeoId, SystemRole.Admin, AdminId,
            Permission.CanSwitchDb, Defaults(SystemRole.Ceo));

        Assert.False(d.IsAllowed);
        Assert.Equal("RootOnly", d.ReasonCode);
    }

    /// <summary>Admin ROOT_CEO flag-ə də toxuna bilməz.</summary>
    [Fact]
    public void Y09_Admin_Cannot_Revoke_A_Root_Ceo_Flag()
    {
        var d = PermissionGuard.CanRevoke(
            SystemRole.Admin, AdminId, SystemRole.HrAdmin, HrId,
            Permission.CanManageBackups, Defaults(SystemRole.Admin));

        Assert.False(d.IsAllowed);
        Assert.Equal("RootCeo", d.ReasonCode);
    }

    /// <summary>Root öz səviyyəsindəki flag-i geri ala bilir — qapı həddindən artıq bağlamamalıdır.</summary>
    [Fact]
    public void Y09_Root_Can_Still_Revoke_A_Root_Only_Flag()
    {
        var d = PermissionGuard.CanRevoke(
            SystemRole.Root, RootId, SystemRole.Ceo, CeoId,
            Permission.CanManageBreakGlass, Defaults(SystemRole.Root));

        Assert.True(d.IsAllowed, d.ReasonCode + ": " + d.Message);
    }

    /// <summary>
    /// <b>Asimmetriya QƏSDƏNDİR.</b> Qanunsuz yolla (legacy sətir, birbaşa DB yazısı) Mağaza
    /// Menecerinə düşmüş anti-fraud flag HƏMİŞƏ geri alına bilməlidir. Əgər burada
    /// <c>CanGrant</c>-ın anti-fraud qaydaları tətbiq olunsaydı, pozuntu DONARDI.
    /// </summary>
    [Fact]
    public void Y09_An_Illegally_Held_Anti_Fraud_Flag_Can_Always_Be_Revoked()
    {
        foreach (var permission in PermissionCatalog.AntiFraudPermissions)
        {
            // Eyni cəhd GRANT olaraq rədd edilir…
            var grant = PermissionGuard.CanGrant(
                SystemRole.Root, RootId, SystemRole.StoreManager, ManagerId,
                permission, Defaults(SystemRole.Root));
            Assert.False(grant.IsAllowed);

            // …lakin GERİ ALMA keçməlidir.
            var revoke = PermissionGuard.CanRevoke(
                SystemRole.Root, RootId, SystemRole.StoreManager, ManagerId,
                permission, Defaults(SystemRole.Root));
            Assert.True(revoke.IsAllowed, $"{permission}: {revoke.ReasonCode}");
        }
    }

    /// <summary>Y-01 ilə birgə: Mağaza Meneceri kamera operatorunun flag-ini geri ala bilməz.</summary>
    [Fact]
    public void Y09_Revoke_Still_Enforces_The_Strict_Hierarchy()
    {
        var actor = With(SystemRole.StoreManager, granted: new[] { Permission.CanControlUserPermissions });

        var d = PermissionGuard.CanRevoke(
            SystemRole.StoreManager, ManagerId, SystemRole.CameraOperator, CameraId,
            Permission.CanIssueFines, actor);

        Assert.False(d.IsAllowed);
        Assert.Equal("Hierarchy", d.ReasonCode);
    }

    /// <summary>Öz-özündən geri alma da bağlıdır (deadlock/lockout vektoru).</summary>
    [Fact]
    public void Y09_Revoke_Blocks_Self_Targeting()
    {
        var d = PermissionGuard.CanRevoke(
            SystemRole.Root, RootId, SystemRole.Root, RootId,
            Permission.CanSwitchDb, Defaults(SystemRole.Root));

        Assert.False(d.IsAllowed);
        Assert.Equal("SelfEscalation", d.ReasonCode);
    }

    /// <summary>Naməlum flag fail-closed rədd olunur (legacy seed / silinmiş flag).</summary>
    [Fact]
    public void Y09_Unknown_Permission_Is_Rejected_On_Both_Paths()
    {
        var bogus = (Permission)int.MaxValue;

        Assert.Equal("UnknownPermission", PermissionGuard
            .CanGrant(SystemRole.Root, RootId, SystemRole.Seller, ManagerId, bogus, Defaults(SystemRole.Root))
            .ReasonCode);
        Assert.Equal("UnknownPermission", PermissionGuard
            .CanRevoke(SystemRole.Root, RootId, SystemRole.Seller, ManagerId, bogus, Defaults(SystemRole.Root))
            .ReasonCode);
    }

    /// <summary>Aktor konteksti verilməyibsə qərar fail-closed rədd edilir.</summary>
    [Fact]
    public void Y09_Null_Actor_Context_Fails_Closed()
    {
        Assert.Equal("NoActorContext", PermissionGuard
            .CanGrant(SystemRole.Root, RootId, SystemRole.Seller, ManagerId,
                Permission.CanReportIncident, null!).ReasonCode);
        Assert.Equal("NoActorContext", PermissionGuard
            .CanRevoke(SystemRole.Root, RootId, SystemRole.Seller, ManagerId,
                Permission.CanReportIncident, null!).ReasonCode);
    }

    // ═══════════════════════ Y-04 — kiosk PIN axını tenant scope-u ═══════════════════════ //

#pragma warning disable CS0618 // ForTests — deterministik test scope-u
    private static readonly TenantScope TenantA = TenantScope.ForTests(
        new Guid("aaaa0000-0000-0000-0000-00000000000a"));
#pragma warning restore CS0618

    private static readonly Guid PinEmployee = new("bbbb0000-0000-0000-0000-00000000000b");

    /// <summary>
    /// <b>Y-04-ün mərkəzi qaydası.</b> Root scope <c>app.is_master='true'</c> qoyur (RLS bypass),
    /// tenant filtrini söndürür və <c>audit_logs.tenant_id</c>-ni NULL edir. PIN sahibi HƏMİŞƏ
    /// konkret tenant-ın işçisidir — bu yol fail-closed bağlanmalıdır.
    /// <para>Sabotaj: <c>AuthenticateAsync</c>-dəki <c>tenantScope.IsRoot</c> yoxlamasını sil.</para>
    /// </summary>
    [Fact]
    public async Task Y04_Root_Scope_Is_Rejected_For_Pin_Authentication()
    {
        var store = new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 0, null, false));
        var uc = MakePinUseCase(store, new ScopeRecordingAudit(), verifyResult: true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => uc.AuthenticateAsync(TenantScope.Root, PinEmployee, "1234", null));
    }

    /// <summary>
    /// Uğurlu axında HƏR DB oxu/yazısı və HƏR audit yazısı ÇAĞIRANIN scope-u ilə getməlidir.
    /// Əvvəl doqquz sətrin hamısı sabit <c>TenantScope.Root</c> idi.
    /// </summary>
    [Fact]
    public async Task Y04_Every_Read_Write_And_Audit_Row_Carries_The_Callers_Scope()
    {
        var store = new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 2, null, false));
        var audit = new ScopeRecordingAudit();
        var uc = MakePinUseCase(store, audit, verifyResult: true);

        var r = await uc.AuthenticateAsync(TenantA, PinEmployee, "1234", null);

        Assert.Equal(AuthOutcome.Success, r.Outcome);
        Assert.NotEmpty(store.SeenScopes);
        Assert.NotEmpty(audit.SeenScopes);
        Assert.All(store.SeenScopes, s => Assert.Same(TenantA, s));
        Assert.All(audit.SeenScopes, s => Assert.Same(TenantA, s));
    }

    /// <summary>Uğursuz cəhd yolunda da (sayğac yazısı + audit) scope itmir.</summary>
    [Fact]
    public async Task Y04_The_Failure_Path_Also_Carries_The_Scope()
    {
        var store = new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 0, null, false));
        var audit = new ScopeRecordingAudit();
        var uc = MakePinUseCase(store, audit, verifyResult: false);

        var r = await uc.AuthenticateAsync(TenantA, PinEmployee, "0000", null);

        Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
        Assert.All(store.SeenScopes, s => Assert.Same(TenantA, s));
        Assert.All(audit.SeenScopes, s => Assert.Same(TenantA, s));
    }

    /// <summary>
    /// Tenant konteksti portu inject edilməyibsə köhnə (scope-suz) overload SÜKUTLA
    /// Root-a düşməməlidir — məhz bu davranış Y-04 idi.
    /// </summary>
    [Fact]
    public async Task Y04_The_Legacy_Overload_Fails_Closed_Without_An_Ambient_Tenant()
    {
        var uc = MakePinUseCase(
            new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 0, null, false)),
            new ScopeRecordingAudit(), verifyResult: true);

#pragma warning disable CS0618 // qəsdən köhnə overload çağırılır
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => uc.AuthenticateAsync(PinEmployee, "1234", null));
#pragma warning restore CS0618
    }

    // ═══════════════════════ Y-35 — PIN kilid parametrləri ═══════════════════════ //

    /// <summary>Root-un dəyəri OXUNUR: 3 cəhd / 60 dəqiqə → 3-cü səhvdə 60 dəqiqəlik kilid.</summary>
    [Fact]
    public async Task Y35_Lockout_Uses_The_Root_Configured_Limits()
    {
        var store = new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 2, null, false));
        var limits = new FakeLimits(maxAttempts: 3, lockoutMinutes: 60);
        var uc = MakePinUseCase(store, new ScopeRecordingAudit(), verifyResult: false, limits: limits);

        var r = await uc.AuthenticateAsync(TenantA, PinEmployee, "0000", null);

        Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
        Assert.Equal(3, store.LastFailed);
        Assert.NotNull(store.LastLocked);
        // Defolt 15 dəqiqə OXUNSAYDI bu bərabərlik pozulardı.
        Assert.Equal(60, (int)Math.Round((store.LastLocked!.Value - FixedNow).TotalMinutes));
    }

    /// <summary>Limitlər per-tenant-dır — oxu çağıranın scope-u ilə getməlidir.</summary>
    [Fact]
    public async Task Y35_Limits_Are_Read_With_The_Callers_Tenant_Scope()
    {
        var limits = new FakeLimits(maxAttempts: 5, lockoutMinutes: 15);
        var uc = MakePinUseCase(
            new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 0, null, false)),
            new ScopeRecordingAudit(), verifyResult: true, limits: limits);

        await uc.AuthenticateAsync(TenantA, PinEmployee, "1234", null);

        Assert.Contains(SystemLimitKey.PinMaxFailedAttempts, limits.SeenKeys);
        Assert.Contains(SystemLimitKey.PinLockoutMinutes, limits.SeenKeys);
        Assert.All(limits.SeenScopes, s => Assert.Same(TenantA, s));
    }

    /// <summary>Qüsurlu Root sətri girişi bloklamır, amma «limitsiz cəhd» də yaratmır.</summary>
    [Theory]
    [InlineData(0, 0, 5, 15)]          // yazılmayıb → SPEC defoltu
    [InlineData(-4, -9, 5, 15)]        // mənfi → SPEC defoltu
    [InlineData(3, 60, 3, 60)]         // normal
    [InlineData(9999, 99999, 100, 1440)] // həddən böyük → tavan
    public void Y35_Malformed_Limits_Are_Clamped_Not_Fatal(
        int rawAttempts, int rawMinutes, int expectedAttempts, int expectedMinutes)
    {
        var policy = PinPolicy.From(rawAttempts, rawMinutes);
        Assert.Equal(expectedAttempts, policy.MaxFailedAttempts);
        Assert.Equal(expectedMinutes, policy.LockoutMinutes);
        // PIN uzunluğu bu açarlardan asılı deyil — toxunulmamalıdır.
        Assert.Equal(PinPolicy.Default.MinPinLength, policy.MinPinLength);
        Assert.Equal(PinPolicy.Default.MaxPinLength, policy.MaxPinLength);
    }

    /// <summary>K-21 görünürlük siyahısı: bu iki açar artıq «qoşulmuş» sayılmalıdır.</summary>
    [Theory]
    [InlineData(SystemLimitKey.PinMaxFailedAttempts)]
    [InlineData(SystemLimitKey.PinLockoutMinutes)]
    public void Y35_Pin_Keys_Are_Marked_As_Wired(SystemLimitKey key)
        => Assert.True(SystemLimitUsage.IsWired(key));

    /// <summary>
    /// Kiosk check-in axını <c>PinAuthUseCase</c> ilə EYNİ sayğac sütunlarını yazır
    /// (<c>pin_failed_attempts</c>, <c>pin_locked_until</c>). Biri Root-un dəyərini, digəri
    /// hardcode 5/15-i işlətsəydi, eyni hesab iki fərqli qaydaya görə kilidlənərdi.
    /// <para>Sabotaj: <c>MorningCheckInUseCase</c>-dəki <c>policy</c> oxusunu
    /// <c>PinPolicy.Default</c>-a qaytar.</para>
    /// </summary>
    [Fact]
    public async Task Y35_Morning_Check_In_Uses_The_Same_Root_Configured_Limits()
    {
        var creds = new ScopeRecordingStore(new EmployeeCredentials(PinEmployee, "hash", null, 2, null, false));
        var limits = new FakeLimits(maxAttempts: 3, lockoutMinutes: 60);
        var uc = new MorningCheckInUseCase(
            new StubClock(FixedNow), new StubHasher(false), creds,
            new AllowAllFace(), new StubAttendance(), new ScopeRecordingAudit(), limits);

        var r = await uc.StartAsync(StoreScope.AllStores(TenantA), PinEmployee, Guid.NewGuid(), "0000");

        Assert.Equal(CheckInOutcome.PinLocked, r.Outcome);   // defolt 5 ilə hələ InvalidPin olardı
        Assert.Equal(3, creds.LastFailed);
        Assert.Equal(60, (int)Math.Round((creds.LastLocked!.Value - FixedNow).TotalMinutes));
    }

    private sealed class AllowAllFace : IFaceControlService
    {
        public bool IsAvailable => true;
        public Task<FaceGateResult> VerifyAsync(Guid u, FaceGatePoint p, CancellationToken ct = default)
            => Task.FromResult(new FaceGateResult(FaceGateOutcome.Allowed, 0.9, null));
    }

    private sealed class StubAttendance : IAttendanceStore
    {
        public Task<Guid> CreatePendingAsync(Guid e, DateTimeOffset s, CancellationToken ct = default)
            => Task.FromResult(Guid.NewGuid());
        public Task<AttendanceVerifyResult> VerifyAsync(Guid a, Guid o, CancellationToken ct = default)
            => Task.FromResult(new AttendanceVerifyResult(true, null, null, null, false, 0));
        public Task<bool> RejectAsync(Guid a, Guid o, string r, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RevertVerificationAsync(Guid a, Guid o, CancellationToken ct = default) => Task.FromResult(true);
    }

    // ═══════════════════════════ test dublyorları ═══════════════════════════ //

    private static readonly DateTimeOffset FixedNow = new(2026, 9, 1, 9, 0, 0, TimeSpan.Zero);

    private static PinAuthUseCase MakePinUseCase(
        ScopeRecordingStore store, ScopeRecordingAudit audit, bool verifyResult, ISystemLimits? limits = null)
        => new(store, new StubHasher(verifyResult), new StubTotp(true), audit,
            new StubClock(FixedNow), PinPolicy.Default, limits, ambientTenant: null);

    private sealed class ScopeRecordingStore : IEmployeeCredentialsStore
    {
        private readonly EmployeeCredentials? _c;
        public readonly List<TenantScope> SeenScopes = new();
        public int LastFailed;
        public DateTimeOffset? LastLocked;

        public ScopeRecordingStore(EmployeeCredentials? c)
        {
            _c = c;
            LastFailed = c?.FailedAttempts ?? 0;
            LastLocked = c?.LockedUntilUtc;
        }

        [Obsolete("scope-suz yol testdə də çağırılmamalıdır")]
        public Task<EmployeeCredentials?> GetAsync(Guid id, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz GetAsync çağırıldı — Y-04 pozuntusu.");

        public Task<EmployeeCredentials?> GetAsync(TenantScope scope, Guid id, CancellationToken ct = default)
        {
            SeenScopes.Add(scope);
            return Task.FromResult(_c);
        }

        [Obsolete("scope-suz yol testdə də çağırılmamalıdır")]
        public Task UpdateAttemptsAsync(Guid id, int failed, DateTimeOffset? locked, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz UpdateAttemptsAsync çağırıldı — Y-04 pozuntusu.");

        public Task UpdateAttemptsAsync(TenantScope scope, Guid id, int failed, DateTimeOffset? locked, CancellationToken ct = default)
        {
            SeenScopes.Add(scope);
            LastFailed = failed;
            LastLocked = locked;
            return Task.CompletedTask;
        }
    }

    private sealed class ScopeRecordingAudit : IAuditLog
    {
        public readonly List<TenantScope> SeenScopes = new();

        [Obsolete("scope-suz audit sətri tenant_id-ni NULL yazar")]
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz audit yazısı — Y-04 pozuntusu.");

        public Task WriteAsync(string action, Guid? subjectId, TenantScope scope, CancellationToken ct = default)
        {
            SeenScopes.Add(scope);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeLimits : ISystemLimits
    {
        private readonly int _maxAttempts;
        private readonly int _lockoutMinutes;
        public readonly List<SystemLimitKey> SeenKeys = new();
        public readonly List<TenantScope> SeenScopes = new();

        public FakeLimits(int maxAttempts, int lockoutMinutes)
        {
            _maxAttempts = maxAttempts;
            _lockoutMinutes = lockoutMinutes;
        }

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        [Obsolete("scope-suz limit oxusu başqa tenant-ın konfiqurasiyasını sızdıra bilər")]
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => throw new InvalidOperationException("Scope-suz limit oxusu.");

        public ValueTask<int> GetIntAsync(TenantScope scope, SystemLimitKey key, CancellationToken ct = default)
        {
            SeenKeys.Add(key);
            SeenScopes.Add(scope);
            return new ValueTask<int>(key switch
            {
                SystemLimitKey.PinMaxFailedAttempts => _maxAttempts,
                SystemLimitKey.PinLockoutMinutes => _lockoutMinutes,
                _ => 0,
            });
        }
    }

    private sealed class StubHasher : IPinHasher
    {
        private readonly bool _r;
        public StubHasher(bool r) => _r = r;
        public string Hash(string pin) => "hash-" + pin;
        public bool Verify(string pin, string hash) => _r;
        public bool IsUsingCurrentPepper(string hash) => true;
    }

    private sealed class StubTotp : ITotpVerifier
    {
        private readonly bool _r;
        public StubTotp(bool r) => _r = r;
        public bool Verify(string secret, string code) => _r;
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public StubClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }
}
