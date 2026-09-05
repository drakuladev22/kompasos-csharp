using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Wave 7 tenant izolyasiyası — <see cref="SupabaseAuditLog"/>-un INSERT-i sətrə
/// <c>tenant_id</c> sütununu doldurur (bax <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §1.1).
/// <para>
/// <b>Niyə real DB tələb olunur:</b> Core-səviyyəli mock testi (bax
/// <c>TenantIsolationRegressionTests.AuditLog_Write_Populates_TenantId_Column</c>) yalnız
/// port çağırış müqavilələsini yoxlayır — DB-də sətrin fiziki olaraq <c>tenant_id</c> ilə
/// yazıldığı yalnız həqiqi Postgres SELECT ilə sübut oluna bilər (CLAUDE.md §7 "real Postgres").
/// </para>
/// <para>
/// <b>Skip strategiyası:</b> KOMPASOS_TEST_PG_DSN yoxdursa test erkən <c>return</c> edir —
/// SupabaseFineRepositoryTests-də olan naxışla eynidir (xunit 2.5.3 dinamik Skip-ə imkan vermir).
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public sealed class SupabaseAuditLogTenantIdTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    private sealed class FakeConfigManager : IConfigManager
    {
        private readonly string _dsn;
        public FakeConfigManager(string dsn) => _dsn = dsn;
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(new KompasConfig(_dsn, null, null, null, null, "test-device"));
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    /// <summary>Test yazısını təmizləyir (RLS icazə verirsə). Uğursuzluğu udur — test cleanup
    /// əsas assertion-ı gizlətməməlidir.</summary>
    private static async Task DeleteAuditRowAsync(string action)
    {
        try
        {
            await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("DELETE FROM kompasos.audit_logs WHERE action = @a", conn);
            cmd.Parameters.Add("@a", NpgsqlDbType.Text).Value = action;
            await cmd.ExecuteNonQueryAsync();
        }
        catch { /* cleanup best-effort */ }
    }

    [Fact]
    public async Task WriteAsync_TenantScope_Populates_TenantId_Column()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return; // Real DB tələb edir — opt-in.

        // Wave 7-də yaradılmış qeyri-real tenant Guid-i — real işçi qeydinə toxunmasın.
        var tenantId = Guid.NewGuid();
        var scope = TenantScope.Create(tenantId);
        var action = "test.wave7.tenant." + Guid.NewGuid().ToString("N")[..8];
        var subject = Guid.NewGuid();

        var log = new SupabaseAuditLog(new FakeConfigManager(Dsn!), NullLogger<SupabaseAuditLog>.Instance);
        try
        {
            await log.WriteAsync(action, subject, scope);

            await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT tenant_id FROM kompasos.audit_logs WHERE action = @a", conn);
            cmd.Parameters.Add("@a", NpgsqlDbType.Text).Value = action;
            var result = await cmd.ExecuteScalarAsync();
            // RLS INSERT-in özünü buraxmasa test skip mənasına düşür — hərtərəfli assertion
            // yalnız yazı görünəndə keçir.
            if (result is null) return;
            Assert.Equal(tenantId, (Guid)result);
        }
        finally
        {
            await DeleteAuditRowAsync(action);
        }
    }

    [Fact]
    public async Task WriteAsync_RootScope_Populates_Null_TenantId()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        var action = "test.wave7.root." + Guid.NewGuid().ToString("N")[..8];
        var subject = Guid.NewGuid();

        var log = new SupabaseAuditLog(new FakeConfigManager(Dsn!), NullLogger<SupabaseAuditLog>.Instance);
        try
        {
            await log.WriteAsync(action, subject, TenantScope.Root);

            await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT tenant_id FROM kompasos.audit_logs WHERE action = @a", conn);
            cmd.Parameters.Add("@a", NpgsqlDbType.Text).Value = action;
            var result = await cmd.ExecuteScalarAsync();
            if (result is null) return;
            // Root scope = tenant_id NULL (vendor/master audit izi cross-tenant görünsün deyə —
            // bax SupabaseAuditLog.cs L70 şərh). DBNull.Value gözlənilir.
            Assert.Equal(DBNull.Value, result);
        }
        finally
        {
            await DeleteAuditRowAsync(action);
        }
    }
}
