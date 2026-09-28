using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// İşçi rolunun oxunuşu (POS həddi + manual cərimə iyerarxiyası) — canlı ssenari 2026-09-28.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="SupabasePosThresholdRoleLookup"/> rolu <c>employees.role</c>-dan
/// oxuyurdu. Bazada belə sütun YOXDUR, sorğu <c>42703</c> atırdı, rol <c>null</c> qayıdırdı və
/// cərimə qapısı HƏR manual cəriməni rədd edirdi. Vahid testlər in-memory portla keçirdi, yəni
/// qüsur yalnız real bazada göründü. Bu testlər SQL-i sxem faylına bağlayır: bazasız, amma
/// bazanın özündən.
/// </para>
/// </summary>
public class RoleLookupReadsThePositionTests
{
    private static string TableBlock(string table)
    {
        var sql = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "installer", "migrations", "00-base-schema.sql"));
        var m = Regex.Match(sql, @"CREATE TABLE IF NOT EXISTS kompasos\." + table + @" \((.*?)\n\);", RegexOptions.Singleline);
        Assert.True(m.Success, $"00-base-schema.sql-də kompasos.{table} cədvəli tapılmadı");
        return m.Groups[1].Value;
    }

    private static HashSet<string> Columns(string table) =>
        TableBlock(table).Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("CONSTRAINT", System.StringComparison.Ordinal))
            .Select(l => l.Split(' ')[0])
            .ToHashSet();

    [Fact]
    public void The_employee_table_has_no_role_column_so_the_role_must_come_from_the_position()
    {
        var employees = Columns("employees");

        Assert.Contains("position_id", employees);
        Assert.DoesNotContain("role", employees);
        Assert.DoesNotContain("role_code", employees);
        Assert.DoesNotContain("system_role", employees);
    }

    [Fact]
    public void The_lookup_reads_the_role_through_the_position_join()
    {
        var roleExpr = PositionSchemaResolver.BuildSchema(Columns("positions")).RoleColumnExpr;
        var sql = SupabasePosThresholdRoleLookup.BuildRoleSql(roleExpr);

        Assert.Contains("JOIN kompasos.positions p ON p.id = e.position_id", sql);
        Assert.DoesNotContain("LEFT JOIN", sql);   // vəzifəsiz işçi → sətir yoxdur → null (fail-closed)
        Assert.Contains("e.tenant_id = @tenantId", sql);
        Assert.DoesNotMatch(@"\be\.role\b|SELECT role\b", sql);
    }

    [Fact]
    public void Every_position_column_the_lookup_reads_exists_in_the_schema()
    {
        var positions = Columns("positions");
        var sql = SupabasePosThresholdRoleLookup.BuildRoleSql(PositionSchemaResolver.BuildSchema(positions).RoleColumnExpr);

        foreach (Match m in Regex.Matches(sql, @"\bp\.([a-z_]+)"))
            Assert.Contains(m.Groups[1].Value, positions);
    }
}
