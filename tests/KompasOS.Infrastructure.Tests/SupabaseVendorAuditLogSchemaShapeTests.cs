using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Vendor;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabaseVendorAuditLog"/>-un SQL formasını kilidləyir.
/// <para>
/// Bu cədvəl IMMUTABLE audit yoludur — sonrakı bir refaktorinq «rahatlıq üçün» UPSERT/UPDATE
/// əlavə etsə, Master aktorunun izi dəyişdirilə bilən olardı. Aşağıdakı testlər həmin dəyişikliyi
/// dərhal qırmızıya salır.
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class SupabaseVendorAuditLogSchemaShapeTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    // ─────────────────── SQL mətninin forması ─────────────────── //

    [Fact]
    public void Yazi_Vendor_Sxemindeki_vendor_audit_logs_Cedveline_Gedir()
    {
        var sql = SupabaseVendorAuditLog.InsertSql;

        Assert.Contains("INSERT INTO vendor.vendor_audit_logs", sql, StringComparison.Ordinal);
        // Tenant sxemi ilə qarışdırılmamalıdır — vendor audit-i cross-tenant-dır.
        Assert.DoesNotContain("kompasos.", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Sorgu_YALNIZ_INSERT_dir_UPDATE_DELETE_UPSERT_YOXDUR()
    {
        var sql = SupabaseVendorAuditLog.InsertSql;

        Assert.DoesNotContain("UPDATE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ON CONFLICT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TRUNCATE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sinif_Yalniz_Bir_SQL_Sabiti_Saxlayir_Ve_O_INSERT_dir()
    {
        // Başqa bir SQL sabiti əlavə edilsə (məs. düzəliş üçün UPDATE), bu test onu görür.
        var sqlFields = Array.FindAll(
            typeof(SupabaseVendorAuditLog).GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static),
            f => f.FieldType == typeof(string));

        Assert.Single(sqlFields);
        Assert.Equal(nameof(SupabaseVendorAuditLog.InsertSql), sqlFields[0].Name);
    }

    [Fact]
    public void Gozlenilen_Sutunlar_Yazilir_Ve_occurred_at_Server_Saatidir()
    {
        var sql = SupabaseVendorAuditLog.InsertSql;

        Assert.Contains("(id, vendor_account_id, action, reason, occurred_at)", sql, StringComparison.Ordinal);
        Assert.Contains("gen_random_uuid()", sql, StringComparison.Ordinal);
        // TIME-1: klient saatı audit-də etibarlı deyil — vaxtı DB verir.
        Assert.Contains("now()", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void vendor_account_id_FK_Pozuntusundan_Alt_Sorgu_Ile_Qorunur()
    {
        // Master aktoru `vendor.vendor_accounts`-da olmaya bilər. Birbaşa yazsaydıq 23503
        // (FK) hər Master əməliyyatını sındırardı — alt-sorğu uyğunluq yoxdursa NULL verir.
        Assert.Contains(
            "(SELECT va.id FROM vendor.vendor_accounts va WHERE va.id = @actor)",
            SupabaseVendorAuditLog.InsertSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Sorgu_100_Faiz_Parametrlidir_Sətir_Birlesdirmesi_Yoxdur()
    {
        var sql = SupabaseVendorAuditLog.InsertSql;

        Assert.Contains("@actor", sql, StringComparison.Ordinal);
        Assert.Contains("@action", sql, StringComparison.Ordinal);
        Assert.Contains("@reason", sql, StringComparison.Ordinal);
        // Sabit tam olduğu üçün formatlanma yeri qalmır — interpolyasiya izi olmamalıdır.
        Assert.DoesNotContain("{", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("'", sql, StringComparison.Ordinal);
    }

    // ─────────────────── Aktorun kimliyi İTMİR ─────────────────── //

    [Fact]
    public void Aktor_Verilibse_reason_Sutununda_Guid_Saxlanilir()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"master_actor={id:D}", SupabaseVendorAuditLog.DescribeActor(id));
    }

    [Theory]
    [InlineData(null)]
    public void Aktor_Null_dursa_Sistem_Emeliyyati_Kimi_Yazilir(object? _)
    {
        Assert.Equal("master_actor=(sistem)", SupabaseVendorAuditLog.DescribeActor(null));
    }

    [Fact]
    public void Aktor_Guid_Empty_dirse_Sistem_Emeliyyati_Kimi_Yazilir()
    {
        // `Guid.Empty` FK-da onsuz da uyğunlaşmır və «naməlum aktor» mənasını daşıyır.
        Assert.Equal("master_actor=(sistem)", SupabaseVendorAuditLog.DescribeActor(Guid.Empty));
    }

    // ─────────────────── Fail-loud müqaviləsi ─────────────────── //

    [Fact]
    public async Task Bos_Action_Rədd_Olunur()
    {
        var sut = new SupabaseVendorAuditLog(new NullConfigManager(), NullLogger<SupabaseVendorAuditLog>.Instance);
        await Assert.ThrowsAsync<ArgumentException>(
            () => sut.WriteImmutableAsync("   ", Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task DSN_Yoxdursa_SUKUTLA_Kecmir_Istisna_Atir()
    {
        // `SupabaseAuditLog`-dakı bootstrap yumşaqlığı BURADA OLMAMALIDIR: Master paneli
        // yalnız konfiqurasiya hazır olduqda açılır, audit boşluğu üçün legitim səbəb yoxdur.
        var sut = new SupabaseVendorAuditLog(new NullConfigManager(), NullLogger<SupabaseVendorAuditLog>.Instance);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sut.WriteImmutableAsync("master.tenants.listed", Guid.NewGuid(), CancellationToken.None));
        Assert.Contains("audit", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Port_Interfeysi_Yalniz_Yazi_Metodu_Acir()
    {
        // `IVendorAuditLog` oxuma/silmə metodu ELAN ETMİR — immutable müqaviləsi tip
        // səviyyəsində də qorunur.
        var methods = typeof(IVendorAuditLog).GetMethods();
        Assert.Single(methods);
        Assert.Equal(nameof(IVendorAuditLog.WriteImmutableAsync), methods[0].Name);
    }

    // ─────────────────── Real Postgres (opt-in) ─────────────────── //
    //
    // Sətir sabitləri SQL-in Postgres tərəfindən qəbul edildiyini SÜBUT ETMİR — skalyar
    // alt-sorğulu INSERT sintaksisi və sütun adları yalnız canlı bazada yoxlanıla bilər.
    // DSN yoxdursa test erkən qayıdır (SupabaseFineRepositorySchemaShapeTests ilə eyni naxış).

    [Fact]
    public async Task Real_Postgres_de_INSERT_Plan_Edilir_Sutunlar_Mövcuddur()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();

        // Cədvəl yoxdursa testi UĞURSUZ etmək yanlış siqnal olardı (vendor sxemi opsional
        // provisioning-dir) — sadəcə keçilir.
        await using (var probe = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'vendor' AND table_name = 'vendor_audit_logs')", conn))
        {
            if (!(bool)(await probe.ExecuteScalarAsync())!) return;
        }

        // PREPARE: sorğu PLAN edilir, sətir YAZILMIR — audit cədvəlinə test zibili düşmür.
        await using var cmd = new NpgsqlCommand(SupabaseVendorAuditLog.InsertSql, conn);
        cmd.Parameters.Add("@actor", NpgsqlTypes.NpgsqlDbType.Uuid).Value = DBNull.Value;
        cmd.Parameters.Add("@action", NpgsqlTypes.NpgsqlDbType.Text).Value = "test.shape";
        cmd.Parameters.Add("@reason", NpgsqlTypes.NpgsqlDbType.Text).Value = "test";
        await cmd.PrepareAsync();
        Assert.True(cmd.IsPrepared);
    }

    /// <summary>DSN qaytarmayan config — «bootstrap» vəziyyətini simulyasiya edir.</summary>
    private sealed class NullConfigManager : KompasOS.Core.Interfaces.IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";

        public Task<KompasOS.Core.Interfaces.KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasOS.Core.Interfaces.KompasConfig?>(null);
    }
}
