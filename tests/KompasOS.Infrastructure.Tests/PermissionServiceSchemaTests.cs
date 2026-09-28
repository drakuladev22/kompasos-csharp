using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabasePermissionService"/> SQL-lərini CANLI sxemə kilidləyir.
/// <para>
/// BUG-IN ÖZÜ: sorğular mövcud olmayan sütun adlarına müraciət edirdi və runtime-da
/// <c>42703 undefined_column</c> atırdı — <c>column p.flag_key does not exist</c>.
/// <c>HasPermissionAsync</c> RBAC-ın nüvəsidir, ona görə onu çağıran HƏR ekran çökürdü
/// (real crash: 29 ekran açıldıqdan sonra proses 0xE0434352 ilə dayandı).
/// </para>
/// <para>
/// Canlı sxem (schema-snapshot ilə təsdiqlənib):
/// <list type="bullet">
/// <item><c>v_effective_permissions</c>: user_id | tenant_id | flag_code | category |
///   is_granted | is_overridden | actor_priority</item>
/// <item><c>user_permission_overrides</c>: id | user_id | flag_code |
///   effect <c>kompasos.permission_effect</c> (GRANT|DENY) | reason | granted_by |
///   created_at | expires_at, UNIQUE (user_id, flag_code)</item>
/// <item><c>employees</c>: <b>`role` sütunu YOXDUR</b> — rol <c>positions.code</c>-dadır</item>
/// </list>
/// Bu testlər DB tələb etmir: sxem faktları SQL mətnində kilidlənir.
/// </para>
/// </summary>
public class PermissionServiceSchemaTests
{
    private static readonly string[] AllStatements =
    {
        SupabasePermissionService.HasPermissionSql,
        SupabasePermissionService.ListEffectiveSql,
        SupabasePermissionService.GrantSql,
        SupabasePermissionService.RevokeSql,
        SupabasePermissionService.BuildReadRolesSql("UPPER(p.code)"),
    };

    // ─────────────────────────── HasPermission ─────────────────────────── //

    [Fact]
    public void HasPermissionSql_Uses_Live_View_Columns()
    {
        var sql = SupabasePermissionService.HasPermissionSql;

        Assert.Contains("kompasos.v_effective_permissions", sql);
        Assert.Contains("p.flag_code = @k", sql);
        Assert.Contains("p.is_granted = TRUE", sql);
        // Köhnə (42703 atan) forma.
        Assert.DoesNotContain("p.flag_key", sql);
        Assert.DoesNotContain("p.granted =", sql);
    }

    /// <summary>View-də <c>tenant_id</c> var — employees üzərindən EXISTS alt-sorğusu lazım deyil.</summary>
    [Fact]
    public void HasPermissionSql_Filters_Tenant_Directly_On_The_View()
    {
        var sql = SupabasePermissionService.HasPermissionSql;

        Assert.Contains("p.tenant_id = @tenantId", sql);
        Assert.DoesNotContain("kompasos.employees", sql);
    }

    /// <summary>Root scope-un cross-tenant yolu qalır (@tenantId NULL → filter düşür).</summary>
    [Fact]
    public void HasPermissionSql_Keeps_Root_Scope_Escape_Hatch()
    {
        Assert.Contains("@tenantId::uuid IS NULL", SupabasePermissionService.HasPermissionSql);
    }

    // ──────────────── Bir istifadəçinin BÜTÜN effektiv icazələri ──────────────── //

    /// <summary>
    /// «Hansı istifadəçi hansı bölmələri görür» sorğusu EYNİ görünüşdən və EYNİ sütun
    /// adları ilə oxuyur. Ayrı sorğu olduğu üçün sütun sürüşməsi burada müstəqil baş verə
    /// bilər — <c>HasPermissionSql</c> testi onu tutmazdı.
    /// </summary>
    [Fact]
    public void ListEffectiveSql_Uses_Live_View_Columns()
    {
        var sql = SupabasePermissionService.ListEffectiveSql;

        Assert.Contains("kompasos.v_effective_permissions", sql);
        Assert.Contains("p.flag_code", sql);
        Assert.Contains("p.is_granted", sql);
        Assert.Contains("p.user_id = @u", sql);
        Assert.DoesNotContain("p.flag_key", sql);
    }

    /// <summary>
    /// <c>is_granted</c> SQL-də SÜZÜLMÜR — C# tərəf sətir sayına baxır.
    ///
    /// <para>
    /// Səbəb: sıfır sətir «bu istifadəçi görünüşdə yoxdur» (deaktiv, yaxud vəzifəsiz)
    /// deməkdir və bu, məlumat qüsurudur — login rədd edilir. <c>WHERE is_granted</c>
    /// yazsaydıq həmin hal «icazəsi yoxdur» ilə qarışardı və istifadəçi səbəbi görünməyən
    /// boş proqrama düşərdi.
    /// </para>
    /// </summary>
    [Fact]
    public void ListEffectiveSql_Returns_Every_Flag_Not_Only_The_Granted_Ones()
    {
        var sql = SupabasePermissionService.ListEffectiveSql;

        Assert.DoesNotContain("is_granted = TRUE", sql);
    }

    /// <summary>Tenant süzgəci və Root cross-tenant yolu burada da var.</summary>
    [Fact]
    public void ListEffectiveSql_Keeps_The_Tenant_Filter()
    {
        var sql = SupabasePermissionService.ListEffectiveSql;

        Assert.Contains("p.tenant_id = @tenantId", sql);
        Assert.Contains("@tenantId::uuid IS NULL", sql);
    }

    /// <summary>
    /// Produksiya adapteri interfeysin BOŞ defoltuna güvənmir. Defolt <c>null</c>
    /// qaytarır — yəni «bu adapter cavab vermir» — və o, sükutla produksiyaya sızsaydı
    /// bölmə görünürlüyü yenə köhnə kod matrisindən qurulardı.
    /// </summary>
    [Fact]
    public void The_production_adapter_really_implements_ListEffectiveAsync()
    {
        var method = typeof(SupabasePermissionService).GetMethod(
            nameof(KompasOS.Core.Interfaces.IPermissionService.ListEffectiveAsync));

        Assert.NotNull(method);
        Assert.Equal(typeof(SupabasePermissionService), method!.DeclaringType);
    }

    // ─────────────────────────── Grant / Revoke ─────────────────────────── //

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Override_Upserts_Use_Live_Table_Columns(bool grant)
    {
        var sql = grant ? SupabasePermissionService.GrantSql : SupabasePermissionService.RevokeSql;

        Assert.Contains("(user_id, flag_code, effect, granted_by, created_at)", sql);
        Assert.Contains("ON CONFLICT (user_id, flag_code) DO UPDATE", sql);
        Assert.Contains("::kompasos.permission_effect", sql);
        // Köhnə (42703 atan) sütunlar.
        Assert.DoesNotContain("flag_key", sql);
        Assert.DoesNotContain("granted_at", sql);
        Assert.DoesNotContain("granted = TRUE", sql);
        Assert.DoesNotContain("granted = FALSE", sql);
    }

    /// <summary>
    /// <c>expires_at</c> bu iki sorğuda YAZILMIR — müddətli override ayrı funksionallıqdır;
    /// adi grant/revoke onu sükutla sıfırlamamalıdır.
    /// </summary>
    [Fact]
    public void Override_Upserts_Do_Not_Touch_Expiry()
    {
        Assert.DoesNotContain("expires_at", SupabasePermissionService.GrantSql);
        Assert.DoesNotContain("expires_at", SupabasePermissionService.RevokeSql);
    }

    // ─────────────────────────── ReadRoles ─────────────────────────── //

    /// <summary>
    /// <c>employees.role</c> sütunu MÖVCUD DEYİL — rol <c>positions</c> join-u ilə oxunur.
    /// Rol ifadəsi <see cref="PositionSchemaResolver"/>-dən gəlir (login ilə eyni mənbə).
    /// </summary>
    [Fact]
    public void ReadRolesSql_Joins_Positions_Instead_Of_Nonexistent_Employee_Role_Column()
    {
        var sql = SupabasePermissionService.BuildReadRolesSql("UPPER(p.code)");

        Assert.Contains("LEFT JOIN kompasos.positions p ON p.id = e.position_id", sql);
        Assert.Contains("UPPER(p.code)", sql);
        // Köhnə (42703 atan) forma: `SELECT id, role FROM kompasos.employees`.
        Assert.DoesNotContain(", role FROM", sql);
        Assert.DoesNotContain("e.role", sql);
    }

    /// <summary>Resolver hansı sütunu qaytarırsa qaytarsın, SQL onu olduğu kimi qəbul edir.</summary>
    [Theory]
    [InlineData("UPPER(p.role_code)")]
    [InlineData("UPPER(p.role)")]
    [InlineData("UPPER(p.system_role)")]
    [InlineData("UPPER(p.code)")]
    [InlineData(PositionSchemaResolver.RoleFallbackExpr)]
    public void ReadRolesSql_Embeds_The_Resolver_Expression(string roleExpr)
    {
        var sql = SupabasePermissionService.BuildReadRolesSql(roleExpr);

        Assert.Contains(roleExpr, sql);
        Assert.Contains("AS role_code", sql);
    }

    /// <summary>Tenant filteri employees üzərində qalır (SEC-008 — cross-tenant rol oxunmasın).</summary>
    [Fact]
    public void ReadRolesSql_Keeps_Tenant_Guard()
    {
        var sql = SupabasePermissionService.BuildReadRolesSql("UPPER(p.code)");

        Assert.Contains("@tenantId::uuid IS NULL", sql);
        Assert.Contains("e.tenant_id = @tenantId", sql);
    }

    // ─────────────────────────── Ümumi ─────────────────────────── //

    /// <summary>Faylın heç bir sorğusunda `flag_key` qalmamalıdır.</summary>
    [Fact]
    public void No_Statement_Mentions_The_Nonexistent_flag_key_Column()
    {
        Assert.All(AllStatements, sql => Assert.DoesNotContain("flag_key", sql));
    }

    /// <summary>Bütün dəyərlər parametrlə ötürülür — SQL-də literal UUID/açar yoxdur.</summary>
    [Fact]
    public void All_Statements_Are_Parameterised()
    {
        Assert.Contains("@u", SupabasePermissionService.HasPermissionSql);
        Assert.Contains("@k", SupabasePermissionService.HasPermissionSql);
        Assert.Contains("@ids", SupabasePermissionService.BuildReadRolesSql("UPPER(p.code)"));
    }

    /// <summary>
    /// Kataloq açarları <c>permission_flags.code</c> konvensiyasına uyğundur
    /// (SPEC seed-i 64 ədəd idi; <c>can_use_branch_chat</c> filiallar arası söhbətlə
    /// birlikdə əlavə olundu — bax <see cref="Permission.CanUseBranchChat"/>).
    /// </summary>
    [Fact]
    public void Catalog_DbKeys_Match_permission_flags_code_Convention()
    {
        // 69 — üç KPI/hədiyyə flag-i (2026-09-28).
        Assert.Equal(69, PermissionCatalog.All.Count);
        Assert.All(PermissionCatalog.All, d =>
        {
            Assert.StartsWith("can_", d.DbKey);
            Assert.True(d.DbKey.All(c => char.IsAsciiLetterLower(c) || c == '_'),
                $"'{d.DbKey}' snake_case deyil — permission_flags.code seed-i ilə uyğunsuzluq riski.");
        });
    }
}
