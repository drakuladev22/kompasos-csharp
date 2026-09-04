using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-49 — <c>installer/migrations/003-db-switch-and-reminders.sql</c> ilə
/// C# kodunun SQL-i arasındakı müqavilə.
///
/// <para>
/// <b>Nə sınmışdı:</b> dörd cədvəl (<c>db_endpoints</c>, <c>read_only_flags</c>,
/// <c>offline_buffer</c>, <c>payment_reminders_log</c>) canlı sxemdə yox idi. Kod tərəfi
/// düzgün yazılmışdı və fail-closed dayanırdı, lakin DDL heç vaxt yazılmamışdı — yəni DB
/// keçidi, read-only rejim, bufer ölçməsi və ödəniş xatırlatmaları RUNTIME-da bloklu idi.
/// </para>
///
/// <para>
/// <b>Niyə bu test lazımdır:</b> miqrasiya faylı ilə kodun SQL-i AYRI-AYRI yerlərdədir və
/// heç bir kompilyator onları tutuşdurmur. Bir sütun adı fərqli yazılsa (məs.
/// <c>masked_connection_string</c>), DDL uğurla icra olunar, kod isə istifadəçi ekranı
/// açanda <c>42703</c> ilə çökər — məhz FAZA 4-də tapılan 14 sütun-uyğunsuzluğunun sinfi.
/// Test həmin boşluğu offline (canlı DB olmadan) bağlayır.
/// </para>
///
/// <para>
/// <b>Əhatə dairəsi:</b> yalnız MÖVCUDLUQ və AD uyğunluğu. Tip/constraint semantikası burada
/// yoxlanmır — onu miqrasiyanın öz `DO $$` yoxlama bloku canlı bazada edir.
/// </para>
/// </summary>
public class DbSwitchMigrationDdlContractTests
{
    private const string MigrationFileName = "003-db-switch-and-reminders.sql";

    /// <summary>
    /// Cədvəl → kodun SQL-ində HƏQİQƏTƏN işlədilən sütunlar.
    /// Mənbə: <c>SupabaseDbSwitchStores.cs</c> və <c>SupabaseOpsRepositories.cs</c>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> RequiredColumns =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // SELECT id, tenant_id, kind, display_name, masked_connection, is_active, created_at
            ["db_endpoints"] = new[]
            {
                "id", "tenant_id", "kind", "display_name", "masked_connection", "is_active", "created_at",
            },
            // INSERT (tenant_id, reason, entered_at) … ON CONFLICT (tenant_id)
            ["read_only_flags"] = new[] { "tenant_id", "reason", "entered_at" },
            // WHERE sync_status IN (…) AND tenant_id = @t; SET flush_requested_at = now()
            ["offline_buffer"] = new[] { "tenant_id", "sync_status", "flush_requested_at" },
            // INSERT (stage_key, sent_at) … ON CONFLICT (stage_key)
            ["payment_reminders_log"] = new[] { "stage_key", "sent_at" },
        };

    private static string MigrationPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var path = Path.Combine(dir!.FullName, "installer", "migrations", MigrationFileName);
        Assert.True(File.Exists(path), $"Miqrasiya faylı tapılmadı: {path}");
        return path;
    }

    private static string Sql() => File.ReadAllText(MigrationPath());

    /// <summary>Verilmiş cədvəlin <c>CREATE TABLE … ( … )</c> gövdəsini çıxarır.</summary>
    private static string TableBody(string sql, string table)
    {
        var start = sql.IndexOf($"CREATE TABLE IF NOT EXISTS kompasos.{table}", StringComparison.Ordinal);
        Assert.True(start >= 0, $"`CREATE TABLE … kompasos.{table}` tapılmadı.");

        var open = sql.IndexOf('(', start);
        Assert.True(open > 0, $"kompasos.{table} üçün açıq mötərizə tapılmadı.");

        var depth = 0;
        for (var i = open; i < sql.Length; i++)
        {
            if (sql[i] == '(') depth++;
            else if (sql[i] == ')')
            {
                depth--;
                if (depth == 0) return sql[(open + 1)..i];
            }
        }
        Assert.Fail($"kompasos.{table} üçün bağlanan mötərizə tapılmadı.");
        return string.Empty;
    }

    [Fact]
    public void Migration_creates_all_four_missing_tables()
    {
        var sql = Sql();

        foreach (var table in RequiredColumns.Keys)
            Assert.Contains($"CREATE TABLE IF NOT EXISTS kompasos.{table}", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kodun SQL-ində adı çəkilən HƏR sütun DDL-də olmalıdır — əks halda cədvəl yaranar,
    /// sorğu isə `42703` (undefined_column) ilə çökər.
    /// </summary>
    [Fact]
    public void Every_column_used_by_code_exists_in_the_ddl()
    {
        var sql = Sql();
        var missing = new List<string>();

        foreach (var (table, columns) in RequiredColumns)
        {
            var body = TableBody(sql, table);
            foreach (var column in columns)
            {
                // Sütun tərifi sətrin başında (boşluqlardan sonra) adla başlayır.
                var declared = Regex.IsMatch(body, $@"(?m)^\s*{Regex.Escape(column)}\s+\w",
                    RegexOptions.IgnoreCase);
                if (!declared) missing.Add($"{table}.{column}");
            }
        }

        Assert.True(missing.Count == 0,
            "Kodun işlətdiyi bu sütunlar miqrasiya DDL-ində YOXDUR (runtime 42703):\n  "
            + string.Join("\n  ", missing));
    }

    /// <summary>
    /// Hər yeni cədvəldə RLS AKTİV olmalıdır. RLS-siz tenant cədvəli — A şirkətinin
    /// operatorunun B şirkətinin DB endpoint kataloqunu oxuması deməkdir.
    /// </summary>
    [Fact]
    public void Every_new_table_enables_row_level_security_with_a_policy()
    {
        var sql = Sql();

        foreach (var table in RequiredColumns.Keys)
        {
            Assert.Contains($"ALTER TABLE kompasos.{table} ENABLE ROW LEVEL SECURITY;", sql, StringComparison.Ordinal);
            Assert.Contains($"ALTER TABLE kompasos.{table} FORCE ROW LEVEL SECURITY;", sql, StringComparison.Ordinal);
            Assert.Matches(new Regex($@"CREATE POLICY \w+ ON kompasos\.{Regex.Escape(table)}\b"), sql);
        }
    }

    /// <summary>
    /// Vendor jurnalı istisnadır: <c>payment_reminders_log</c>-un <c>tenant_id</c>-si YOXDUR
    /// (stage_key kontekstini özü daşıyır), ona görə policy tenant müqayisəsi deyil,
    /// <c>current_is_master()</c> olmalıdır. Səhvən tenant policy-si qoyulsa, vendor
    /// planlayıcısı öz yazdığı sətri GÖRƏ BİLMƏZ və hər turda təkrar xatırlatma göndərər.
    /// </summary>
    [Fact]
    public void Vendor_reminder_log_is_master_scoped_not_tenant_scoped()
    {
        var sql = Sql();
        var body = TableBody(sql, "payment_reminders_log");

        Assert.DoesNotContain("tenant_id", body, StringComparison.Ordinal);
        Assert.Contains("CREATE POLICY master_only ON kompasos.payment_reminders_log", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Miqrasiya idempotent olmalıdır — operator faylı iki dəfə icra edə bilər (ilk icrada
    /// şəbəkə kəsildi, yenidən yapışdırdı). `IF NOT EXISTS`-siz `CREATE TABLE` ikinci icrada
    /// bütün transaksiyanı sındırar və qismən tətbiq olunmuş sxem qalar.
    /// </summary>
    [Fact]
    public void Migration_is_idempotent()
    {
        var sql = Sql();

        var createTables = Regex.Matches(sql, @"CREATE TABLE(?!\s+IF NOT EXISTS)", RegexOptions.IgnoreCase);
        Assert.True(createTables.Count == 0,
            $"`IF NOT EXISTS`-siz {createTables.Count} `CREATE TABLE` var — təkrar icra sınar.");

        var createIndexes = Regex.Matches(sql, @"CREATE (?:UNIQUE )?INDEX(?!\s+IF NOT EXISTS)", RegexOptions.IgnoreCase);
        Assert.True(createIndexes.Count == 0,
            $"`IF NOT EXISTS`-siz {createIndexes.Count} `CREATE INDEX` var — təkrar icra sınar.");

        // Policy-lər `CREATE POLICY … IF NOT EXISTS` dəstəkləmir, ona görə hər biri
        // əvvəlcə DROP olunmalıdır.
        var policies = Regex.Matches(sql, @"CREATE POLICY (\w+) ON (kompasos\.\w+)");
        Assert.NotEmpty(policies);
        foreach (Match p in policies)
            Assert.Contains($"DROP POLICY IF EXISTS {p.Groups[1].Value} ON {p.Groups[2].Value};",
                sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Miqrasiya RLS köməkçiləri olmadan icra edilməməlidir — fail-closed ön şərt.
    /// </summary>
    [Fact]
    public void Migration_refuses_to_run_without_rls_helpers()
    {
        var sql = Sql();

        Assert.Contains("current_tenant_id", sql, StringComparison.Ordinal);
        Assert.Contains("current_is_master", sql, StringComparison.Ordinal);
        Assert.Contains("RAISE EXCEPTION", sql, StringComparison.Ordinal);
    }
}
