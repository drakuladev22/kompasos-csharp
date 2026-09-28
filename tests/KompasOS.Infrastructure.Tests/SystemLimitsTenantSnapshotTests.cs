using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabaseSystemLimits"/> şirkət scope-unda açarları BİR sorğu ilə oxuyur (canlı ssenari
/// 2026-09-28: «Fasiləyə çıx» 8 açarı ayrı-ayrı Sinqapura soruşurdu, >10 s). Sorğu şirkət
/// süzgəcisiz ola bilməz — əks halda başqa şirkətin limiti bu şirkətin qərarına düşərdi.
/// </summary>
public class SystemLimitsTenantSnapshotTests
{
    [Fact]
    public void The_snapshot_reads_only_the_company_rows()
    {
        var sql = SupabaseSystemLimits.TenantSnapshotSql("limit_key", "limit_value");

        Assert.Equal("SELECT limit_key, limit_value FROM kompasos.system_limits WHERE tenant_id = @tenantId", sql);
        Assert.DoesNotContain("IS NULL", sql);   // Root qolu burada YOXDUR — o, açar-açar yoldadır
    }
}
