using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Vendor;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// LİSENZİYA ZƏNCİRİ — kod ilə <c>installer/migrations/005-vendor-license-chain.sql</c>
/// arasındakı müqavilə.
///
/// <para>
/// <b>Nə sınmışdı:</b> Master License Panel-in kodu tam yazılmışdı, lakin altındakı YEDDİ
/// vendor cədvəli heç bir yerdə yaradılmırdı. Repozitoriyalar fail-closed yazılıb —
/// cədvəl yoxdursa <c>NotSupportedException</c> atırlar — yəni panel açılırdı, sonra HƏR
/// əməliyyat istisna ilə dayanırdı. Lisenziya idarəsi praktiki olaraq mövcud deyildi.
/// </para>
///
/// <para>
/// <b>Niyə test lazımdır:</b> DDL faylı ilə repozitoriyaların SQL-i AYRI yerlərdədir və heç
/// bir kompilyator onları tutuşdurmur. Bir sütun adı fərqli yazılsa, miqrasiya uğurla icra
/// olunar, kod isə operator paneli açanda <c>42703</c> ilə çökər.
/// </para>
/// </summary>
public class VendorLicenseChainDdlContractTests
{
    private const string MigrationFileName = "005-vendor-license-chain.sql";

    /// <summary>
    /// Cədvəl → kodun SQL-ində HƏQİQƏTƏN yazdığı/oxuduğu sütunlar.
    /// Mənbə: <c>SupabaseVendorSubscriptionRepository</c>, <c>SupabaseVendorTelemetryRepository</c>,
    /// <c>CertificateMasterAuthGuard</c>, <c>SupabaseTenantLicenseWriter</c>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> RequiredColumns =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["tenant_subscriptions"] = new[]
            {
                "id", "tenant_id", "license_key_encrypted", "activation_date", "next_check_at",
                "grace_days", "status", "last_change_reason", "last_changed_by", "last_changed_at",
                "killed_at", "killed_reason",
            },
            ["kill_switch_orders"] = new[]
            {
                "id", "tenant_id", "master_actor_id", "ordered_at", "effective_at",
                "reason", "data_export_url", "status", "audit_sealed", "audit_sealed_at", "executed_at",
            },
            ["update_broadcasts"] = new[]
            {
                "id", "tenant_id", "target_version", "issued_at", "force_restart_at",
                "issued_by", "acknowledged_at",
            },
            ["tenant_telemetry"] = new[]
            {
                "id", "tenant_id", "period_start", "period_end", "daily_active_users",
                "total_fines_issued", "sync_conflicts", "crash_count", "app_version", "extras",
            },
            ["master_actors"] = new[] { "id", "revoked_at" },
            ["master_certificates"] = new[] { "id", "actor_id", "revoked_at" },
            ["master_auth_events"] = new[] { "id", "actor_id", "outcome" },
            ["tenant_endpoints"] = new[]
            {
                "id", "tenant_id", "dsn_encrypted", "host_hint", "created_by",
                "last_attempt_at", "last_success_at", "last_error", "revoked_at",
            },
            ["tenant_license_outbox"] = new[]
            {
                "id", "tenant_id", "desired_status", "expires_at", "grace_days", "reason",
                "actor_id", "created_at", "attempts", "last_attempt_at", "last_error", "delivered_at",
            },
        };

    private static string Sql()
    {
        var path = Path.Combine(TestPaths.RepoRoot, "installer", "migrations", MigrationFileName);
        Assert.True(File.Exists(path), $"Miqrasiya faylı tapılmadı: {path}");
        return File.ReadAllText(path);
    }

    // ─────────────── cədvəllər və sütunlar ───────────────

    /// <summary>Doqquz cədvəlin hamısı yaradılır.</summary>
    [Fact]
    public void The_migration_creates_every_table_the_vendor_code_talks_to()
    {
        var sql = Sql();
        var missing = RequiredColumns.Keys
            .Where(t => !sql.Contains($"CREATE TABLE IF NOT EXISTS vendor.{t}", StringComparison.Ordinal))
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "Bu vendor cədvəlləri miqrasiyada yaradılmır — panel açılıb hər əməliyyatda "
            + "NotSupportedException atacaq:\n  " + string.Join("\n  ", missing));
    }

    /// <summary>Hər cədvəldə kodun toxunduğu sütunlar var.</summary>
    [Fact]
    public void Every_column_the_code_writes_exists_in_the_ddl()
    {
        var sql = Sql();
        var offenders = new List<string>();

        foreach (var (table, columns) in RequiredColumns)
        {
            var body = TableBody(sql, table);
            foreach (var col in columns)
            {
                // Sütun adı sətir başında (girinti ilə) axtarılır — `tenant_id` sözü
                // `REFERENCES`/`CHECK` içində də keçir və sadə `Contains` yalançı müsbət verərdi.
                if (!Regex.IsMatch(body, $@"^\s+{Regex.Escape(col)}\s+\S", RegexOptions.Multiline))
                    offenders.Add($"vendor.{table}.{col}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Kod bu sütunlara müraciət edir, DDL isə onları yaratmır (runtime 42703):\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Outbox statusları müştəri bazasının <c>kompasos.license_status</c> enum-u ilə
    /// UYĞUN olmalıdır — uyğunsuz dəyər növbəyə düşər, sonra müştəri bazasında
    /// «invalid input value for enum» ilə düşərdi.
    /// </summary>
    [Fact]
    public void The_outbox_check_constraint_matches_the_customer_license_enum()
    {
        var sql = Sql();
        foreach (var state in Enum.GetValues<TenantLicenseState>())
        {
            var dbValue = SupabaseTenantLicenseWriter.StateToDb(state);
            Assert.Contains($"'{dbValue}'", sql, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Bir tenant üçün AKTİV yalnız bir ünvan ola bilər. İki sətir olsaydı, panel birinə
    /// yazıb digərini oxuyar və nəticə «bloklandı, amma işləyir» olardı.
    /// </summary>
    [Fact]
    public void Only_one_active_endpoint_per_tenant_is_allowed()
    {
        var sql = Sql();
        Assert.Contains("ux_tenant_endpoints_active", sql, StringComparison.Ordinal);
        Assert.Matches(
            new Regex(@"CREATE UNIQUE INDEX IF NOT EXISTS ux_tenant_endpoints_active\s+ON vendor\.tenant_endpoints \(tenant_id\) WHERE revoked_at IS NULL",
                      RegexOptions.Singleline),
            sql);
    }

    /// <summary>
    /// Abunəlik də tenant başına TƏKDİR — iki abunəlik sətri panelin hansını göstərdiyini
    /// qeyri-müəyyən edərdi.
    /// </summary>
    [Fact]
    public void Only_one_subscription_per_tenant_is_allowed() =>
        Assert.Contains("ux_tenant_subscriptions_tenant", Sql(), StringComparison.Ordinal);

    /// <summary>
    /// Master auth izi APPEND-ONLY-dir və vaxtı SERVER təyin edir (TIME-1). Client vaxtı
    /// qəbul edilsəydi, «kim nə vaxt Master oldu» sualının cavabı saxtalaşdırıla bilərdi.
    /// </summary>
    [Fact]
    public void The_master_auth_trail_is_append_only_and_server_timed()
    {
        var sql = Sql();
        Assert.Contains("trg_master_auth_append_only", sql, StringComparison.Ordinal);
        Assert.Contains("trg_master_auth_server_time", sql, StringComparison.Ordinal);
        Assert.Contains("enforce_vendor_server_created_at", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Vendor sxemi YALNIZ <c>kompasos_vendor</c>-a açılır. Müştəri rolu
    /// (<c>kompasos_app</c>) burada ADI BELƏ keçməməlidir — keçsəydi, müştəri öz
    /// abunəliyini oxuya/dəyişə bilərdi.
    /// </summary>
    [Fact]
    public void The_vendor_schema_is_never_granted_to_the_customer_role()
    {
        // Şərh sətirləri ÇIXARILIR: fayl `kompasos_app`-in NİYƏ qrant almadığını izah edir,
        // izahat isə icra olunmur. Xam mətn üzərində yoxlama məhz həmin şərhə ilişirdi.
        var sql = string.Join("\n", Sql()
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith("--", StringComparison.Ordinal)));

        Assert.Contains("kompasos_vendor", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("kompasos_app", sql, StringComparison.Ordinal);
    }

    // ─────────────── sirr sızması ───────────────

    /// <summary>
    /// <b>Host ipucu paroldan TƏMİZDİR.</b> Bu sətir paneldə göstərilir və skrinşota düşə
    /// bilər; DSN-in özü isə yalnız şifrəli sütunda qalır.
    /// </summary>
    [Theory]
    [InlineData("postgresql://user:sUpErGizli@db.example.com:5432/postgres", "db.example.com:5432")]
    [InlineData("Host=db.example.com;Port=6543;Username=u;Password=sUpErGizli", "db.example.com:6543")]
    public void The_host_hint_never_contains_the_password(string dsn, string expected)
    {
        var hint = SupabaseTenantLicenseWriter.HostHintOf(dsn);

        Assert.Equal(expected, hint);
        Assert.DoesNotContain("sUpErGizli", hint, StringComparison.Ordinal);
    }

    /// <summary>Tanınmayan format istisna ATMIR — ipucu diaqnostikadır, kritik yol deyil.</summary>
    [Fact]
    public void An_unparsable_dsn_yields_a_placeholder_hint_instead_of_throwing() =>
        Assert.Equal("(naməlum host)", SupabaseTenantLicenseWriter.HostHintOf("bu DSN deyil ==="));

    // ─────────────── status xəritəsi ───────────────

    /// <summary>Kod enum-u ↔ DB dəyəri dövrü itkisizdir.</summary>
    [Theory]
    [InlineData(TenantLicenseState.Active, "AKTIV")]
    [InlineData(TenantLicenseState.PaymentPending, "ODENIS_GOZLENILIR")]
    [InlineData(TenantLicenseState.Deactivated, "DEAKTIV")]
    public void The_license_state_mapping_round_trips(TenantLicenseState state, string dbValue)
    {
        Assert.Equal(dbValue, SupabaseTenantLicenseWriter.StateToDb(state));
        Assert.Equal(state, SupabaseTenantLicenseWriter.StateFromDb(dbValue));
    }

    /// <summary>
    /// Naməlum DB dəyəri FAIL-CLOSED oxunur: «aktiv» saysaydıq, zədəli sətir bloklanmış
    /// müştərini işlək göstərərdi.
    /// </summary>
    [Fact]
    public void An_unknown_database_value_reads_as_deactivated() =>
        Assert.Equal(TenantLicenseState.Deactivated, SupabaseTenantLicenseWriter.StateFromDb("ZIBIL"));

    // ─────────────── köməkçi ───────────────

    /// <summary>Verilmiş cədvəlin <c>CREATE TABLE … ( … )</c> gövdəsini çıxarır.</summary>
    private static string TableBody(string sql, string table)
    {
        var start = sql.IndexOf($"CREATE TABLE IF NOT EXISTS vendor.{table}", StringComparison.Ordinal);
        Assert.True(start >= 0, $"`CREATE TABLE … vendor.{table}` tapılmadı.");

        var open = sql.IndexOf('(', start);
        Assert.True(open > 0, $"vendor.{table} üçün açıq mötərizə tapılmadı.");

        var depth = 0;
        for (var i = open; i < sql.Length; i++)
        {
            if (sql[i] == '(') depth++;
            else if (sql[i] == ')')
            {
                depth--;
                if (depth == 0) return sql[open..i];
            }
        }

        Assert.Fail($"vendor.{table} gövdəsi bağlanmır.");
        return string.Empty;
    }
}
