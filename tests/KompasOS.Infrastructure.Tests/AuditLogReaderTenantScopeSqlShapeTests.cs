using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using System.Threading;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-05 — audit oxusunun kirayəçiyə bağlılığının SQL-forma regressiyası.
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseAuditLogReader.QueryPageAsync</c> bağlantını
/// <c>OpenConnectionAsync</c> ilə açırdı (GUC yox → RLS kontekstsiz) və WHERE hissəsi
/// <c>WHERE 1=1</c> ilə başlayıb heç bir süzgəcdə <c>tenant_id</c> işlətmirdi. RLS
/// konfiqurasiyasından asılı olaraq audit ekranı ya SIFIR, ya BÜTÜN kirayəçilərin
/// sətirlərini qaytarırdı. Audit izi CLAUDE.md-də qırmızı xəttdir.
/// </para>
/// <para>
/// <b>Niyə SQL-forma testi (canlı DB deyil):</b> tapıntı SQL mətninin ÖZÜNDƏDİR — filtr
/// var/yox sualı DB olmadan da qəti cavablanır və test CI-də şəbəkəsiz işləyir.
/// Canlı RLS davranışı ayrıca <c>RlsIntegrationTests</c>-də (Testcontainers) yoxlanılır.
/// </para>
/// </summary>
public class AuditLogReaderTenantScopeSqlShapeTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Canlı sxemə uyğun sütun xəritəsi (schema-snapshot: audit_logs).</summary>
    private static SupabaseAuditLogReader.ColumnMap Columns() => new(
        Id: "id", OccurredAt: "occurred_at", ActorId: "actor_id", ActorName: "NULL::text",
        Action: "action", EntityType: "entity_type", EntityId: "entity_id",
        Reason: "reason", BeforeState: "before_state", AfterState: "after_state",
        MachineName: "machine_name", AppVersion: "app_version", TenantId: "tenant_id");

    private static (string Where, List<(string Name, NpgsqlDbType Type, object Value)> Parms) Build(AuditFilter f)
    {
        var parms = new List<(string Name, NpgsqlDbType Type, object Value)>();
        var where = SupabaseAuditLogReader.BuildWhereClause(Columns(), f, TenantA, parms);
        return (where, parms);
    }

    [Fact]
    public void Where_Always_Starts_With_Tenant_Filter()
    {
        var (where, parms) = Build(new AuditFilter(Limit: 50));

        Assert.StartsWith(" WHERE tenant_id = @tenantId", where);
        Assert.DoesNotContain("1=1", where);
        Assert.Contains(parms, p => p.Name == "@tenantId" && (Guid)p.Value == TenantA);
    }

    /// <summary>
    /// Süzgəclərin HƏR kombinasiyasında tenant filtri qalmalıdır — «istifadəçi süzgəci
    /// təmizləyəndə filtr də düşür» sinfi səhvin qarşısını alır.
    /// </summary>
    [Fact]
    public void Tenant_Filter_Survives_Every_Filter_Combination()
    {
        var filters = new[]
        {
            new AuditFilter(Limit: 50),
            new AuditFilter(Limit: 50, Action: "PIN_OK"),
            new AuditFilter(Limit: 50, EntityType: "fine"),
            new AuditFilter(Limit: 50, ActorId: Guid.NewGuid()),
            new AuditFilter(Limit: 50, Since: DateTimeOffset.UnixEpoch, Until: DateTimeOffset.UnixEpoch.AddDays(1)),
            new AuditFilter(Limit: 50, Search: "leave"),
            new AuditFilter(Limit: 50, Action: "PIN_OK", EntityType: "fine", ActorId: Guid.NewGuid(),
                Since: DateTimeOffset.UnixEpoch, Until: DateTimeOffset.UnixEpoch.AddDays(1), Search: "x"),
        };

        foreach (var f in filters)
        {
            var (where, parms) = Build(f);
            Assert.Contains("tenant_id = @tenantId", where);
            Assert.Contains(parms, p => p.Name == "@tenantId");
        }
    }

    /// <summary>Axtarış sətri hələ də parametrlə gedir — SQL injection səthi açılmayıb.</summary>
    [Fact]
    public void Search_Term_Stays_Parameterized()
    {
        var (where, parms) = Build(new AuditFilter(Limit: 50, Search: "'; DROP TABLE kompasos.audit_logs; --"));

        Assert.DoesNotContain("DROP TABLE", where);
        Assert.Contains(parms, p => p.Name == "@q");
    }

    /// <summary>
    /// Root scope FAIL-CLOSED rədd edilir: kirayəçi audit ekranı «şirkət seçilməyib»
    /// halında sükutla «bütün şirkətlər» mənasını almamalıdır.
    /// </summary>
    [Fact]
    public async Task Root_Scope_Is_Rejected_Fail_Closed()
    {
        var reader = new SupabaseAuditLogReader(
            new StubConfigManager(), NullLogger<SupabaseAuditLogReader>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.QueryPageAsync(TenantScope.Root, new AuditFilter(Limit: 50)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.DistinctActionsAsync(TenantScope.Root));
    }

    /// <summary>Tenant-siz köhnə imzalar bloklanıb — real bazaya belə sorğu getmir.</summary>
    [Fact]
    public async Task Tenantless_Overloads_Are_Blocked()
    {
        var reader = new SupabaseAuditLogReader(
            new StubConfigManager(), NullLogger<SupabaseAuditLogReader>.Instance);

#pragma warning disable CS0618 // bloklanmış imzanın MƏHZ bloklu qaldığını yoxlayırıq
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.QueryPageAsync(new AuditFilter(Limit: 50)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.DistinctActionsAsync());
#pragma warning restore CS0618
    }

    /// <summary>
    /// Minimal <see cref="IConfigManager"/> — testlər rədd yolunu yoxlayır, DSN-ə heç vaxt
    /// çatılmır (RequireTenant metodun İLK sətridir).
    /// </summary>
    private sealed class StubConfigManager : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(null);
    }
}
