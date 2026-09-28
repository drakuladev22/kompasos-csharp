using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Audit Jurnalının «Aktor» sütunu (canlı QA 2026-09-28): canlı sxemdə <c>actor_name</c> yoxdur və
/// sütun hər sətirdə boş idi. Ad indi <c>employees</c>-dən, tapılmasa roldan gəlir.
/// </summary>
public class AuditActorNameTests
{
    [Fact]
    public void Without_a_name_column_the_name_comes_from_employees_then_the_role()
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id", "actor_id", "actor_role", "tenant_id" };

        var expr = SupabaseAuditLogReader.ActorNameExpression(cols, "actor_id");

        Assert.Contains("FROM kompasos.employees ae", expr, StringComparison.Ordinal);
        Assert.Contains("ae.id = kompasos.audit_logs.actor_id", expr, StringComparison.Ordinal);
        Assert.Contains("kompasos.audit_logs.actor_role::text", expr, StringComparison.Ordinal);
        Assert.DoesNotContain("NULL::text", expr, StringComparison.Ordinal);
    }

    [Fact]
    public void A_real_name_column_is_used_as_is()
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "actor_name", "actor_id" };
        Assert.Equal("actor_name", SupabaseAuditLogReader.ActorNameExpression(cols, "actor_id"));
    }

    [Fact]
    public void Without_a_role_column_only_the_employee_lookup_remains()
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "user_id" };
        var expr = SupabaseAuditLogReader.ActorNameExpression(cols, "user_id");

        Assert.StartsWith("(SELECT", expr, StringComparison.Ordinal);
        Assert.Contains("kompasos.audit_logs.user_id", expr, StringComparison.Ordinal);
    }

    /// <summary>
    /// Canlı sxemdə sorğu İCRA OLUNURMU — opt-in (<c>KOMPASOS_LIVE_SMOKE=1</c>). Təsadüfi şirkət
    /// kimliyi ilə: RLS və <c>tenant_id</c> süzgəci boş nəticə verir, heç kimin jurnalı oxunmur.
    /// Axtarış mətni verilir ki, ifadə <c>ILIKE</c> şərtində də sınansın.
    /// </summary>
    [Fact]
    public async Task Audit_query_with_the_name_expression_runs_on_the_live_schema()
    {
        var configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", "kompasos.config");
        if (Environment.GetEnvironmentVariable("KOMPASOS_LIVE_SMOKE") != "1" || !File.Exists(configPath)) return;

        var cfg = new ConfigManager(configPath, MachineKey());
        var loaded = await cfg.LoadAsync();
        if (loaded is null || string.IsNullOrWhiteSpace(loaded.PostgresDsn)) return;

        var reader = new SupabaseAuditLogReader(cfg, NullLogger<SupabaseAuditLogReader>.Instance);
        var (entries, total) = await reader.QueryPageAsync(
            TenantScope.Create(Guid.NewGuid()), new AuditFilter(Search: "smoke", Limit: 5));

        Assert.Empty(entries);
        Assert.Equal(0, total);
    }

    private static string MachineKey()
    {
        var dev = Environment.GetEnvironmentVariable("KOMPASOS_DEV_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(dev)) return $"kompasos::dev::{dev}";
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        var guid = key?.GetValue("MachineGuid") as string;
        return string.IsNullOrEmpty(guid) ? "kompasos::unknown" : $"kompasos::{guid}";
    }
}
