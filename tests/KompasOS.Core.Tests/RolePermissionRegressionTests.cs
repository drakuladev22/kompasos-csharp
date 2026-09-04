using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Senior review — ROL/İCAZƏ sahəsindəki təsdiqlənmiş bug-ların reqressiya testləri.
/// <list type="bullet">
/// <item>#1 — 4 ayrı, bir-birinə zidd <c>ParseRole</c> implementasiyası (indi
///   <see cref="RoleCodeParser"/> tək mənbədir).</item>
/// <item>#4 — <see cref="Employee.HasPermission"/> istifadə anında camera-only hardlock-u
///   yoxlamırdı; korlanmış Position sətri Mağaza Menecerinə cərimə vermə flag-i verirdi.</item>
/// </list>
/// </summary>
public class RolePermissionRegressionTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ───────────────────── #1 RoleCodeParser — vahid rol kodu oxunuşu ───────────────────── //

    /// <summary>
    /// BUG-IN ÖZÜ: `MAGAZA_MENECERI` kodu 4 implementasiyada 3 fərqli nəticə verirdi
    /// (StoreManager / Seller / null). Kanonik kod Python
    /// `domain/value_objects/authorization.py` SystemRole.STORE_MANAGER = "MAGAZA_MENECERI".
    /// </summary>
    [Theory]
    [InlineData("MAGAZA_MENECERI", SystemRole.StoreManager)]
    [InlineData("STORE_MANAGER", SystemRole.StoreManager)]
    [InlineData("magaza_meneceri", SystemRole.StoreManager)]
    [InlineData("  MAGAZA-MENECERI  ", SystemRole.StoreManager)]
    [InlineData("KAMERA_NEZARETCISI", SystemRole.CameraOperator)]
    [InlineData("CAMERA_OPERATOR", SystemRole.CameraOperator)]
    [InlineData("SATICI", SystemRole.Seller)]
    [InlineData("SELLER", SystemRole.Seller)]
    [InlineData("HR_ADMIN", SystemRole.HrAdmin)]
    [InlineData("HR", SystemRole.HrAdmin)]
    [InlineData("ROOT", SystemRole.Root)]
    [InlineData("CEO", SystemRole.Ceo)]
    [InlineData("ADMIN", SystemRole.Admin)]
    public void RoleCodeParser_Resolves_All_Known_Aliases(string code, SystemRole expected)
    {
        Assert.True(RoleCodeParser.TryParse(code, out var role));
        Assert.Equal(expected, role);
        Assert.Equal(expected, RoleCodeParser.Parse(code));
    }

    /// <summary>
    /// Naməlum kod SÜKUTLA Seller-ə DÜŞMƏMƏLİDİR — köhnə implementasiyaların ikisi məhz
    /// bunu edirdi və CEO-nu typo-lu kodla Satıcıya çevirirdi.
    /// </summary>
    [Theory]
    [InlineData("STOR_MANAGER")]
    [InlineData("SUPERVISOR")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void RoleCodeParser_Unknown_Code_Is_FailClosed_Not_Seller(string? code)
    {
        Assert.False(RoleCodeParser.TryParse(code, out _));
        Assert.Null(RoleCodeParser.Parse(code));
    }

    /// <summary>Hər 7 rol üçün kanonik kod var və o kod geri eyni rola parse olunur (round-trip).</summary>
    [Fact]
    public void RoleCodeParser_Canonical_Codes_RoundTrip_For_All_Roles()
    {
        foreach (var role in Enum.GetValues<SystemRole>())
        {
            var code = RoleCodeParser.ToDbCode(role);
            Assert.True(RoleCodeParser.TryParse(code, out var parsed), $"Kanonik kod parse olunmadı: {code}");
            Assert.Equal(role, parsed);
        }
    }

    /// <summary>Kanonik kodlar Python SystemRole enum dəyərləri ilə eyni olmalıdır.</summary>
    [Fact]
    public void RoleCodeParser_Canonical_Codes_Match_Python_Enum_Values()
    {
        Assert.Equal("MAGAZA_MENECERI", RoleCodeParser.ToDbCode(SystemRole.StoreManager));
        Assert.Equal("KAMERA_NEZARETCISI", RoleCodeParser.ToDbCode(SystemRole.CameraOperator));
        Assert.Equal("SATICI", RoleCodeParser.ToDbCode(SystemRole.Seller));
        Assert.Equal("HR_ADMIN", RoleCodeParser.ToDbCode(SystemRole.HrAdmin));
    }

    // ───────────────────── #4 Employee.HasPermission camera-only hardlock ───────────────────── //

    /// <summary>
    /// BUG-IN ÖZÜ: `HasPermission` = `Position.HasFlag(...) || rol-defolt` idi.
    /// `ChangePosition` yalnız `_overrides`-i təmizləyirdi — POSITION-un öz flag dəstinə
    /// toxunmurdu. Legacy/korlanmış positions sətri (və ya DB-yə birbaşa yazılmış flag)
    /// Mağaza Menecerinə `can_issue_fines` verirdi. CLAUDE.md qırmızı xətti.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.Seller)]
    public void StoreTier_Never_Holds_CameraOnly_Flag_Even_If_Position_Row_Is_Corrupt(SystemRole role)
    {
        var position = Position.CreateSystemRole(role);
        // Korlanmış sətrin simulyasiyası: PermissionGuard-ı yan keçib flag-i birbaşa
        // rolun dəstinə yazırıq (DB-dən yüklənmiş legacy sətir məhz belə görünür).
        ForceGrantBypassingGuard(position, Permission.CanIssueFines);
        ForceGrantBypassingGuard(position, Permission.CanVerifyReturns);
        ForceGrantBypassingGuard(position, Permission.CanOverrideReturnTime);

        var emp = Make(position);

        Assert.False(emp.HasPermission(Permission.CanIssueFines, T0));
        Assert.False(emp.HasPermission(Permission.CanVerifyReturns, T0));
        Assert.False(emp.HasPermission(Permission.CanOverrideReturnTime, T0));
    }

    /// <summary>Fərdi GRANT override də camera-only hardlock-u aça bilməz.</summary>
    [Fact]
    public void StoreManager_Grant_Override_Cannot_Unlock_CameraOnly_Flag()
    {
        var emp = Make(Position.CreateSystemRole(SystemRole.StoreManager));
        emp.ApplyOverride(new PermissionOverride(Permission.CanIssueFines, PermissionEffect.Grant, Actor));

        Assert.False(emp.HasPermission(Permission.CanIssueFines, T0));
    }

    /// <summary>
    /// «store-tier» işarəli CUSTOM rol da qorunur — sistem rolu Admin olsa belə
    /// (SPEC §3: custom rol yaradıb qadağanı yan keçmək yolu bağlıdır).
    /// </summary>
    [Fact]
    public void Custom_StoreTier_Position_Is_Also_Blocked_From_CameraOnly()
    {
        var custom = new Position(
            Guid.NewGuid(), "STORE_LEAD", "Mağaza Rəhbəri",
            effectiveSystemRole: SystemRole.Admin, isStoreTier: true);
        ForceGrantBypassingGuard(custom, Permission.CanIssueFines);

        var emp = Make(custom, username: "lead", hasPassword: true, hasPin: false);

        Assert.False(emp.HasPermission(Permission.CanIssueFines, T0));
    }

    /// <summary>Kamera Operatoru öz flag-lərini İTİRMİR — guard yalnız store-tier-ə aiddir.</summary>
    [Fact]
    public void CameraOperator_Keeps_CameraOnly_Defaults()
    {
        var emp = Make(Position.CreateSystemRole(SystemRole.CameraOperator),
            username: "cam", hasPassword: true, hasPin: false);

        Assert.True(emp.HasPermission(Permission.CanIssueFines, T0));
        Assert.True(emp.HasPermission(Permission.CanVerifyReturns, T0));
        Assert.True(emp.HasPermission(Permission.CanOverrideReturnTime, T0));
    }

    /// <summary>
    /// Camera-only OLMAYAN flag-lər Mağaza Menecerində əvvəlki kimi işləyir —
    /// guard həddindən artıq geniş tutulmayıb.
    /// </summary>
    [Fact]
    public void StoreManager_Keeps_Its_NonCameraOnly_Defaults()
    {
        var emp = Make(Position.CreateSystemRole(SystemRole.StoreManager));

        Assert.True(emp.HasPermission(Permission.CanAssignTasks, T0));
        Assert.True(emp.HasPermission(Permission.CanViewEmployeeReports, T0));
    }

    /// <summary>
    /// SEC-001-in tam siyahısı: kataloqdakı HƏR camera-only flag store-tier rolda false.
    /// Kataloqa yeni camera-only flag əlavə olunanda bu test avtomatik onu da tutur.
    /// </summary>
    [Fact]
    public void Every_CameraOnly_Flag_In_Catalog_Is_False_For_StoreTier()
    {
        var sm = Make(Position.CreateSystemRole(SystemRole.StoreManager));
        var seller = Make(Position.CreateSystemRole(SystemRole.Seller));

        foreach (var flag in PermissionCatalog.CameraOnlyPermissions)
        {
            Assert.False(sm.HasPermission(flag, T0), $"StoreManager camera-only flag daşıyır: {flag}");
            Assert.False(seller.HasPermission(flag, T0), $"Seller camera-only flag daşıyır: {flag}");
        }
    }

    // ------- helpers -------

    /// <summary>
    /// Korlanmış/legacy DB sətrinin simulyasiyası: <see cref="Position.Grant"/> PermissionGuard-dan
    /// keçir, ona görə bug-ı reproduksiya etmək üçün flag Root aktoru ilə Root-a bənzər yolla
    /// deyil, birbaşa daxili dəstə yazılmalıdır. Reflection qəsdəndir — məhz «kod yolu ilə
    /// mümkün olmayan, amma DB-dən yüklənə bilən» vəziyyəti modelləşdiririk.
    /// </summary>
    private static void ForceGrantBypassingGuard(Position position, Permission permission)
    {
        var field = typeof(Position).GetField("_grantedFlags",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var set = (HashSet<Permission>)field.GetValue(position)!;
        set.Add(permission);
    }

    private static Employee Make(
        Position position, string? username = null, bool hasPassword = false, bool hasPin = true)
        => new(
            employeeId: Guid.NewGuid(),
            tenantId: Tenant,
            position: position,
            name: new EmployeeName("Test", "İşçi"),
            username: username,
            hasPassword: hasPassword,
            hasPin: hasPin);
}
