using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Root panelinin birdəfəlik oxu SQL-i (canlı QA 2026-10-03 — əvvəl ~130 ardıcıl sorğu idi).
/// Forma DB-siz yoxlanır: tenant qapısı tək-açar oxusundakı ilə EYNİ qalmalıdır — əks halda
/// panel başqa şirkətin parametrlərini göstərərdi.
/// </summary>
public sealed class RootControlBatchReadSqlTests
{
    private static readonly SupabaseRootControlService.SchemaShape Shape =
        new("limit_key", "limit_value", HasTenant: true, HasValueType: true, HasChangedBy: true, HasChangedAt: true);

    [Fact]
    public void Batch_read_keeps_the_tenant_guard_of_the_single_read()
    {
        var sql = SupabaseRootControlService.BuildSelectManySql(Shape);

        Assert.Contains("limit_key = ANY(@keys)", sql, StringComparison.Ordinal);
        Assert.Contains(SupabaseRootControlService.TenantGuard, sql, StringComparison.Ordinal);
        Assert.Contains(SupabaseRootControlService.TenantGuard, SupabaseRootControlService.BuildSelectSql(Shape), StringComparison.Ordinal);
    }

    [Fact]
    public void Batch_read_returns_the_key_with_each_value() =>
        Assert.StartsWith("SELECT limit_key, limit_value FROM kompasos.system_limits",
            SupabaseRootControlService.BuildSelectManySql(Shape), StringComparison.Ordinal);
}
