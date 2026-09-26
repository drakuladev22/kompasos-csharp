using System;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Deaktiv işçilər sorğusu — «İstifadəçi İdarəetməsi»ndəki «Bərpa»nın mənbəyi (canlı QA,
/// 2026-09-26: ekran yalnız aktivləri göstərirdi, deaktiv işçini qaytarmağın yolu yox idi).
/// </summary>
public class InactiveEmployeesSqlShapeTests
{
    [Fact]
    public void Only_this_companys_deactivated_non_anonymized_employees_are_listed()
    {
        var sql = Regex.Replace(SupabaseEmployeeDirectory.BuildListInactiveSql("UPPER(p.code)", "p.name_az"), @"\s+", " ");

        Assert.Contains("WHERE e.tenant_id = @tenantId", sql, StringComparison.Ordinal);
        Assert.Contains("AND e.is_active = FALSE", sql, StringComparison.Ordinal);
        // Anonimləşdirilmiş keçmiş işçinin şəxsi məlumatı silinib — bərpa ediləcək hesab yoxdur.
        Assert.Contains("AND e.data_anonymized_at IS NULL", sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT 200", sql, StringComparison.Ordinal);
    }
}
