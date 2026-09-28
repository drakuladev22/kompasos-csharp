using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Infrastructure.Backup;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Nüsxədən bərpa (2026-09-28) — bazasız yoxlanan hissələr: manifestin hədəflə uyğunluğu,
/// SQL formaları, süzgəc oxunuşu, hədəf bağlantısı və operatora qeydlər. Canlı bərpa ayrıca
/// (<c>LiveRestoreTests</c>) — boş Postgres tələb edir.
/// </summary>
public class TenantRestorePlanTests
{
    private static readonly Guid Tenant = Guid.Parse("0acfb881-e084-41f0-80cc-e7fc90950142");

    private static ManifestTable Table(string name, string filter, long rows, params string[] columns) =>
        new(name, $"tables/{name}.csv", columns, filter, rows, 0, "x");

    private static BackupManifest Manifest(params ManifestTable[] tables) =>
        new(BackupManifest.FormatName, 1, Tenant, DateTimeOffset.UnixEpoch, "test",
            new[] { "00-base-schema.sql", "000-rls-helpers.sql" }, tables, new[] { "permission_flags" });

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, TenantRestoreService.TargetColumn>> Target(
        params (string Table, string Column, bool Generated, bool Required)[] columns) =>
        columns.GroupBy(c => c.Table).ToDictionary(
            g => g.Key,
            g => (IReadOnlyDictionary<string, TenantRestoreService.TargetColumn>)g.ToDictionary(
                c => c.Column, c => new TenantRestoreService.TargetColumn(c.Generated, c.Required)));

    [Fact]
    public void A_matching_target_has_no_problems()
    {
        var manifest = Manifest(
            Table("employees", "tenant_id", 3, "id", "tenant_id", "name"),
            Table("position_permissions", "position_id -> positions.id", 5, "position_id", "flag_code"));
        var target = Target(
            ("employees", "id", false, true), ("employees", "tenant_id", false, false), ("employees", "name", false, false),
            ("employees", "note", false, false),   // hədəfdə ƏLAVƏ, məcburi olmayan sütun — defoltunu alır
            ("position_permissions", "position_id", false, true), ("position_permissions", "flag_code", false, true),
            ("positions", "id", false, true));

        Assert.Empty(TenantRestoreService.CheckCompatibility(manifest, target));
    }

    [Fact]
    public void Every_incompatibility_is_listed_before_anything_is_loaded()
    {
        var manifest = Manifest(
            Table("employees", "tenant_id", 3, "id", "tenant_id", "legacy_col", "full_name"),
            Table("gone_table", "tenant_id", 1, "id"),
            Table("children", "parent_id -> parents.id", 2, "parent_id"),
            Table("weird", "hər hansı şey", 0, "id"));
        var target = Target(
            ("employees", "id", false, true), ("employees", "tenant_id", false, false),
            ("employees", "full_name", true, false),     // hədəfdə hesablanan sütun
            ("employees", "store_id", false, true),      // hədəfdə YENİ məcburi sütun
            ("children", "parent_id", false, true),
            ("weird", "id", false, true));

        var problems = TenantRestoreService.CheckCompatibility(manifest, target);

        Assert.Contains("employees.legacy_col: hədəfdə sütun yoxdur", problems);
        Assert.Contains("employees.full_name: hədəfdə hesablanan sütundur", problems);
        Assert.Contains("employees.store_id: hədəfdə məcburi sütundur, nüsxədə yoxdur", problems);
        Assert.Contains("gone_table: hədəfdə cədvəl yoxdur", problems);
        Assert.Contains("children: valideyn parents.id hədəfdə yoxdur", problems);
        Assert.Contains("weird: tanınmayan süzgəc «hər hansı şey»", problems);
    }

    [Fact]
    public void A_new_required_column_does_not_matter_for_an_empty_table()
    {
        var manifest = Manifest(Table("fines", "tenant_id", 0, "id", "tenant_id"));
        var target = Target(("fines", "id", false, true), ("fines", "tenant_id", false, false), ("fines", "reason", false, true));

        Assert.Empty(TenantRestoreService.CheckCompatibility(manifest, target));
    }

    [Theory]
    [InlineData("tenant_id", null, null, null)]
    [InlineData("position_id -> positions.id", "position_id", "positions", "id")]
    public void Filters_are_read_exactly(string filter, string? owner, string? parent, string? parentColumn)
    {
        var parsed = TenantRestoreService.ParseFilter(filter);
        Assert.NotNull(parsed);
        Assert.Equal((owner, parent, parentColumn), parsed!.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("position_id -> positions")]
    [InlineData(" -> positions.id")]
    [InlineData("a -> b.c -> d.e")]
    public void Malformed_filters_are_refused(string filter) =>
        Assert.Null(TenantRestoreService.ParseFilter(filter));

    [Fact]
    public void Copy_uses_the_manifest_columns_quoted()
    {
        var sql = TenantRestoreService.CopySql(Table("audit_logs", "tenant_id", 1, "id", "we\"ird"));

        Assert.Equal("COPY kompasos.\"audit_logs\" (\"id\", \"we\"\"ird\") FROM STDIN WITH (FORMAT csv, HEADER true)", sql);
    }

    [Fact]
    public void Counts_use_the_same_filter_as_the_export()
    {
        Assert.Equal("SELECT count(*) FROM kompasos.\"employees\" WHERE tenant_id = @t",
            TenantRestoreService.CountSql(Table("employees", "tenant_id", 1)));
        Assert.Equal(
            "SELECT count(*) FROM kompasos.\"position_permissions\" WHERE \"position_id\" IN " +
            "(SELECT p.\"id\" FROM kompasos.\"positions\" p WHERE p.tenant_id = @t)",
            TenantRestoreService.CountSql(Table("position_permissions", "position_id -> positions.id", 1)));
    }

    [Fact]
    public void Dangling_references_follow_match_simple_for_multi_column_keys()
    {
        var sql = TenantRestoreService.DanglingSql("child", new[] { "a", "b" }, "parent", new[] { "x", "y" });

        Assert.Equal(
            "SELECT count(*) FROM kompasos.\"child\" c WHERE c.\"a\" IS NOT NULL AND c.\"b\" IS NOT NULL " +
            "AND NOT EXISTS (SELECT 1 FROM kompasos.\"parent\" p WHERE p.\"x\" = c.\"a\" AND p.\"y\" = c.\"b\")", sql);
    }

    [Fact]
    public void The_load_session_disables_triggers_and_fixes_the_text_format()
    {
        Assert.Contains("session_replication_role = replica", TenantRestoreService.LoadSessionSql, StringComparison.Ordinal);
        Assert.Contains("TimeZone = 'UTC'", TenantRestoreService.LoadSessionSql, StringComparison.Ordinal);
        Assert.Contains("DateStyle = 'ISO, YMD'", TenantRestoreService.LoadSessionSql, StringComparison.Ordinal);
        Assert.Contains("'backup.restored'", TenantRestoreService.AuditSql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_target_connection_has_no_command_timeout_and_keeps_the_tls_policy()
    {
        var local = new NpgsqlConnectionStringBuilder(
            TenantRestoreService.TargetConnectionString("postgresql://u:p@localhost:5433/kompasos_restore?sslmode=disable"));
        var remote = new NpgsqlConnectionStringBuilder(
            TenantRestoreService.TargetConnectionString("postgresql://u:p@db.example.com:5432/yeni?sslmode=disable"));

        Assert.Equal(0, local.CommandTimeout);
        Assert.False(local.Pooling);
        Assert.Equal(SslMode.Disable, local.SslMode);
        Assert.Equal(SslMode.Require, remote.SslMode);
    }

    [Fact]
    public void Notes_warn_about_a_missing_pepper_and_newer_migrations()
    {
        var manifest = Manifest(Table("employees", "tenant_id", 1, "id"));

        var withoutPepper = TenantRestoreService.BuildNotes(
            manifest, new[] { "00-base-schema.sql", "000-rls-helpers.sql", "026-backup-settings.sql" }, secrets: null);
        var withPepper = TenantRestoreService.BuildNotes(
            manifest, new[] { "00-base-schema.sql", "000-rls-helpers.sql" }, new BackupSecrets("p", null, "a2V5"));

        Assert.Contains(withoutPepper, n => n.Contains("pepper-i yoxdur", StringComparison.Ordinal));
        Assert.Contains(withoutPepper, n => n.Contains("sirr açarı yoxdur", StringComparison.Ordinal));
        Assert.Contains(withoutPepper, n => n.Contains("026-backup-settings.sql", StringComparison.Ordinal));
        Assert.DoesNotContain(withPepper, n => n.Contains("pepper", StringComparison.Ordinal));
        Assert.DoesNotContain(withPepper, n => n.Contains("sirr açarı", StringComparison.Ordinal));
        Assert.DoesNotContain(withPepper, n => n.Contains("SONRA gələn", StringComparison.Ordinal));
    }

    [Fact]
    public void The_export_never_includes_generated_columns()
    {
        // Bərpa COPY-si hesablanan sütuna yaza bilmir — ixrac onları heç götürməməlidir.
        Assert.Contains("a.attgenerated = ''", TenantTablePlan.ColumnsSql, StringComparison.Ordinal);
    }
}
