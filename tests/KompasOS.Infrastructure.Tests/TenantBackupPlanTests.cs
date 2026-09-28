using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Backup;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// «Yalnız bu şirkət» nüsxəsinin planı və SQL forması (2026-09-27): hər cədvəl şirkətə
/// süzülür, valideynsiz qlobal cədvəllər xaric olunur, başqa şirkətin sətri heç bir yoldan
/// fayla düşmür.
/// </summary>
public class TenantBackupPlanTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static TenantTablePlan SamplePlan() => TenantTablePlan.Build(
        new Dictionary<string, bool>
        {
            ["employees"] = true,
            ["support_tickets"] = true,
            ["support_messages"] = false,
            ["permission_flags"] = false,
            ["user_permission_overrides"] = false,
        },
        new Dictionary<string, List<string>>
        {
            ["employees"] = new() { "id", "tenant_id", "first_name" },
            ["support_messages"] = new() { "id", "ticket_id", "sender_id", "body" },
            ["user_permission_overrides"] = new() { "user_id", "flag_code", "granted_by" },
        },
        new List<(string, string, string, string)>
        {
            ("support_messages", "ticket_id", "support_tickets", "id"),
            // İcazə kataloquna açar — qlobal cədvəldir, sahiblik vermir.
            ("user_permission_overrides", "flag_code", "permission_flags", "code"),
            ("user_permission_overrides", "user_id", "employees", "id"),
        });

    [Fact]
    public void Tables_with_tenant_id_are_filtered_directly()
    {
        var employees = SamplePlan().Included.Single(t => t.Table == "employees");

        Assert.Equal(OwnerFilter.Direct, employees.Filter);
        Assert.Contains("WHERE tenant_id = '11111111-1111-1111-1111-111111111111'::uuid", employees.CopySql(Tenant), StringComparison.Ordinal);
    }

    /// <summary><c>support_messages</c>-da <c>tenant_id</c> yoxdur — şirkət biletdən gəlir.</summary>
    [Fact]
    public void Child_tables_are_filtered_through_their_owning_parent()
    {
        var messages = SamplePlan().Included.Single(t => t.Table == "support_messages");
        var sql = messages.CopySql(Tenant);

        Assert.Equal(OwnerFilter.ThroughParent, messages.Filter);
        Assert.Contains("\"ticket_id\" IN (SELECT p.\"id\" FROM kompasos.\"support_tickets\" p WHERE p.tenant_id = '11111111-1111-1111-1111-111111111111'::uuid)",
            sql, StringComparison.Ordinal);
    }

    /// <summary>Qlobal kataloqa açar sahiblik vermir — sahib yalnız <c>tenant_id</c>-li valideyndir.</summary>
    [Fact]
    public void Only_a_parent_with_tenant_id_can_own_a_child()
    {
        var overrides = SamplePlan().Included.Single(t => t.Table == "user_permission_overrides");

        Assert.Equal("employees", overrides.ParentTable);
        Assert.Equal("user_id", overrides.OwnerColumn);
    }

    [Fact]
    public void Global_tables_are_excluded_and_listed()
    {
        var plan = SamplePlan();

        Assert.DoesNotContain(plan.Included, t => t.Table == "permission_flags");
        Assert.Contains("permission_flags", plan.ExcludedGlobal);
    }

    /// <summary>Sütunlar ADLA sadalanır: manifestdəki sıra fayldakı ilə həmişə eynidir; CSV + başlıq.</summary>
    [Fact]
    public void Copy_lists_columns_by_name_and_writes_csv_with_a_header()
    {
        var sql = SamplePlan().Included.Single(t => t.Table == "employees").CopySql(Tenant);

        Assert.StartsWith("COPY (SELECT \"id\", \"tenant_id\", \"first_name\" FROM kompasos.\"employees\"", sql, StringComparison.Ordinal);
        Assert.EndsWith("TO STDOUT WITH (FORMAT csv, HEADER true)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Identifiers_are_quoted_so_catalog_names_cannot_break_out()
    {
        Assert.Equal("\"a\"\"b\"", TenantTablePlan.QuoteIdent("a\"b"));
    }

    [Theory]
    [InlineData("id\n1\n2\n", 3)]
    [InlineData("id\n1\n2", 3)]
    [InlineData("a,b\n1,\"x\ny\"\n", 2)]
    [InlineData("a\n\"\"\"q\"\"\n\"\n", 2)]
    [InlineData("a\r\n1\r\n", 2)]
    public void Csv_records_are_counted_without_splitting_quoted_newlines(string csv, long expected)
    {
        var counter = new CsvRecordCounter();
        foreach (var part in new[] { csv[..(csv.Length / 2)], csv[(csv.Length / 2)..] })
            counter.Feed(part);
        Assert.Equal(expected, counter.Complete());
    }

    // ─── SQL forması ───

    private static string Flat(string sql) => Regex.Replace(sql, @"\s+", " ");

    [Fact]
    public void Every_settings_and_record_statement_is_bound_to_the_tenant()
    {
        foreach (var sql in new[]
                 {
                     TenantBackupService.SelectSettingsSql, TenantBackupService.UpdateFolderSql,
                     TenantBackupService.UpdatePrivateKeySql, TenantBackupService.RecordSuccessSql,
                     TenantBackupService.RecordFailureSql, TenantBackupService.ListForRetentionSql,
                     TenantBackupService.DeleteRecordSql, TenantBackupService.LatestSuccessSql,
                 })
            Assert.Contains("tenant_id = @t", Flat(sql), StringComparison.Ordinal);
    }

    /// <summary>Saxlama müddəti və nəticə vaxtları SERVER saatındandır (TIME-1).</summary>
    [Fact]
    public void Dates_come_from_the_server_clock()
    {
        Assert.Contains("CURRENT_DATE + @days", TenantBackupService.InsertRecordSql, StringComparison.Ordinal);
        Assert.Contains("last_success_at = now()", TenantBackupService.RecordSuccessSql, StringComparison.Ordinal);
        Assert.DoesNotContain("restored_at", TenantBackupService.InsertRecordSql, StringComparison.Ordinal);
    }

    /// <summary>İki kompüter eyni şirkətin nüsxəsini paralel almır — kilid tranzaksiyaya bağlıdır.</summary>
    [Fact]
    public void Only_one_computer_backs_up_a_company_at_a_time()
    {
        Assert.Contains("pg_try_advisory_xact_lock", TenantBackupService.TryLockSql, StringComparison.Ordinal);
        Assert.Contains("'kompasos-backup:' || @t::text", TenantBackupService.TryLockSql, StringComparison.Ordinal);
    }

    /// <summary>Köhnə saxta sətirlər (<c>pending://</c>) «uğurlu nüsxə» sayılmır.</summary>
    [Fact]
    public void Old_fake_rows_do_not_count_as_a_successful_backup()
    {
        Assert.Contains("storage_ref NOT LIKE 'pending://%'", TenantBackupService.LatestSuccessSql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_folder_is_refused()
    {
        var probe = TenantBackupService.Probe("nusxeler", Tenant);

        Assert.False(probe.IsWritable);
        Assert.Contains("tam yol", probe.Problem, StringComparison.Ordinal);
    }
}
