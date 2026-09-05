using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// «Filiala iş tapşırma» axınının ÜÇ portunun SQL forması — canlı DB olmadan yoxlanılan
/// invariantlar (<c>KioskHomeRepositorySqlShapeTests</c> naxışı).
///
/// <para>
/// Bu üç sorğunun hər biri SÜKUTLA səhv cavab verə bilən yerdədir:
/// </para>
/// <list type="bullet">
///   <item><c>ListActiveByStoreAsync</c> — süzgəci qaçırsa filialın meneceri tapılmır və
///     istifadəçi «filiala menecer təyin edilməyib» xəbərini alır, halbuki menecer var;</item>
///   <item><c>ListForStoreScopeAsync</c> — mağaza kəsimi itsə başqa filialın işi lövhədə
///     görünər (və əksinə: kəsim həddən sərt olsa lövhə boş qalar);</item>
///   <item><c>ListAwaitingReviewAsync</c> — tenant süzgəci itsə başqa şirkətin sübutu təsdiq
///     növbəsinə düşər.</item>
/// </list>
/// <para>
/// Hər üç səhv EKRANDA NORMAL görünür — məhz buna görə forma sətir səviyyəsində kilidlənir.
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class StoreTaskPortsSqlShapeTests
{
    /// <summary>Canlı sxemin rol/vəzifə ifadələri: <c>kompasos.positions</c>-da
    /// <c>role_code</c>/<c>role</c>/<c>system_role</c> YOXDUR — rol <c>code</c>-dadır
    /// (schema-snapshot.json ilə təsdiqlənib; bax <see cref="PositionSchemaResolver.BuildSchema"/>).</summary>
    private static string LiveRoleExpr => PositionSchemaResolver
        .BuildSchema(LiveSchemaPositionColumns()).RoleColumnExpr;

    private static string LivePositionNameExpr => PositionSchemaResolver
        .BuildSchema(LiveSchemaPositionColumns()).PositionNameExpr;

    /// <summary>schema-snapshot.json-dakı <c>kompasos.positions</c> sütunları (13 ədəd).</summary>
    private static System.Collections.Generic.HashSet<string> LiveSchemaPositionColumns() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            "id", "tenant_id", "code", "name_az", "priority", "is_system", "is_camera_type",
            "description", "is_active", "created_by", "created_at", "updated_at", "is_store_tier",
        };

    private static string StoreEmployeesSql() =>
        SupabaseEmployeeDirectory.BuildListActiveByStoreSql(LiveRoleExpr, LivePositionNameExpr);

    private static string[] AllThreeQueries() => new[]
    {
        StoreEmployeesSql(),
        SupabaseTaskRepository.ListForStoreScopeOutstandingSql,
        SupabaseTaskRepository.ListForStoreScopeHistorySql,
        SupabaseTaskRepository.ListAwaitingReviewSql,
    };

    // ═════════════ İŞ 1 — filialın işçiləri (menecerin tapılması) ═════════════ //

    /// <summary>
    /// Rol MƏNBƏYİ <c>positions</c> join-udur. <c>stores.technical_contact_employee_id</c>
    /// istifadə edilsəydi tapşırıq «diskə baxan adama» yazılardı — bu qərar sənədləşdirilib
    /// (<c>TaskWorkflowUseCase.AssignToStoreAsync</c> şərhi), ona görə sorğu həmin sütuna
    /// TOXUNMAMALIDIR.
    /// </summary>
    [Fact]
    public void Filial_Isciler_Sorgusu_Rolu_Positions_Join_undan_Alir_Texniki_Elaqeden_YOX()
    {
        var sql = StoreEmployeesSql();

        Assert.Contains("LEFT JOIN kompasos.positions p ON p.id = e.position_id", sql, StringComparison.Ordinal);
        Assert.Contains("UPPER(p.code)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("technical_contact_employee_id", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("kompasos.stores", sql, StringComparison.Ordinal);
    }

    /// <summary>Kirayəçi + filial + aktivlik + anonimləşdirmə — DÖRD süzgəcin hamısı SQL-dədir.</summary>
    [Fact]
    public void Filial_Isciler_Sorgusu_Tenant_Filial_Aktivlik_Ve_Anonimlesdirme_Uzre_Suzulur()
    {
        var sql = StoreEmployeesSql();

        Assert.Contains("e.tenant_id = @tenantId", sql, StringComparison.Ordinal);
        Assert.Contains("e.store_id = @storeId", sql, StringComparison.Ordinal);
        Assert.Contains("e.is_active = TRUE", sql, StringComparison.Ordinal);
        // Anonimləşdirilmiş keçmiş işçinin adı «Anonimləşdirilib»-dir; o, filialın məsul
        // şəxsi ola bilməz və menecer axtarışında iştirak etməməlidir.
        Assert.Contains("e.data_anonymized_at IS NULL", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Root qolu YOXDUR.</b> <c>ListActiveAsync</c>-dəki <c>(@tenantId::uuid IS NULL OR …)</c>
    /// forması cross-tenant bootstrap üçün qəsdən açıqdır; menecer axtarışında isə həmin qol
    /// başqa şirkətin menecerini tapmağa imkan verərdi.
    /// </summary>
    [Fact]
    public void Filial_Isciler_Sorgusunda_Root_Ucun_NULL_Qolu_YOXDUR()
    {
        Assert.DoesNotContain("IS NULL OR e.tenant_id", StoreEmployeesSql(), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>LIMIT</c> OLMAMALIDIR: <c>ListActiveAsync</c>-dəki <c>ORDER BY 2 LIMIT 200</c> 200-dən
    /// çox işçisi olan kirayəçidə filialın menecerini siyahıdan sala bilər və nəticə «menecer
    /// yoxdur» kimi — səhv, amma inandırıcı — oxunardı (interfeys müqaviləsi).
    /// </summary>
    [Fact]
    public void Filial_Isciler_Sorgusunda_LIMIT_YOXDUR()
    {
        var sql = StoreEmployeesSql();

        Assert.DoesNotContain("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY e.last_name, e.first_name", sql, StringComparison.Ordinal);
    }

    // ═════════════ İŞ 2/3 — filial lövhəsi + təsdiq növbəsi ═════════════ //

    /// <summary>
    /// Mağaza kəsimi SQL-dədir və massiv PARAMETRİDİR. <c>NULL</c> massiv = <c>AllStores</c>;
    /// BOŞ massiv «hamısı» DEYİL — <c>= ANY('{}')</c> heç nə qaytarmır (layihə müqaviləsi).
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Lovhe_Sorgulari_Magaza_Kesimini_SQL_de_Massiv_Parametri_Ile_Tetbiq_Edir(int index)
    {
        var sql = TaskQueries()[index];

        Assert.Contains("@stores::uuid[] IS NULL OR t.store_id = ANY(@stores::uuid[])", sql, StringComparison.Ordinal);
        // `IN (...)` siyahısı sətir birləşdirməklə qurulsaydı bu, qadağan olunmuş dinamik SQL olardı.
        Assert.DoesNotContain("IN (@", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Tenant süzgəci SƏRTDİR — bu faylın digər sorğularındakı <c>(@t::uuid IS NULL OR …)</c>
    /// Root qolu BURADA OLMAMALIDIR: <c>AllStores</c> + Root birləşməsi «bütün şirkətlərin
    /// bütün tapşırıqları bir lövhədə» demək olardı.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Lovhe_Sorgulari_Sert_Tenant_Suzgeci_Isledir_Root_Qolu_YOXDUR(int index)
    {
        var sql = TaskQueries()[index];

        Assert.Contains("t.tenant_id = @t", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@t::uuid IS NULL", sql, StringComparison.Ordinal);
    }

    /// <summary>«Yalnız açıq» rejimi bağlanmış tapşırıqları SQL-də kəsir; tarixçə rejimi kəsmir.</summary>
    [Fact]
    public void Lovhe_Yalniz_Aciq_Rejimi_Baglanmis_Setirleri_SQL_de_Kesir()
    {
        Assert.Contains("AND t.status NOT IN ('APPROVED', 'CANCELLED')",
            SupabaseTaskRepository.ListForStoreScopeOutstandingSql, StringComparison.Ordinal);

        // Tarixçə variantında status ŞƏRTİ yoxdur — yalnız SIRALAMA açarında görünür.
        var history = SupabaseTaskRepository.ListForStoreScopeHistorySql;
        Assert.DoesNotContain("AND t.status NOT IN", history, StringComparison.Ordinal);
        Assert.Contains("ORDER BY ( t.status NOT IN ('APPROVED', 'CANCELLED') ) DESC, t.deadline",
            Squeeze(history), StringComparison.Ordinal);
    }

    /// <summary>
    /// Sıra HƏR İKİ variantda eynidir: açıq tapşırıqlar üstdə, içində son tarixi ən tez keçən
    /// birinci. «Tarixçəni göstər» keçidi menecerin baxdığı sətri sürüşdürməməlidir.
    /// </summary>
    [Fact]
    public void Lovhenin_Sirasi_Iki_Rejimde_Eynidir()
    {
        const string expected = "ORDER BY ( t.status NOT IN ('APPROVED', 'CANCELLED') ) DESC, t.deadline";

        Assert.Contains(expected, Squeeze(SupabaseTaskRepository.ListForStoreScopeOutstandingSql), StringComparison.Ordinal);
        Assert.Contains(expected, Squeeze(SupabaseTaskRepository.ListForStoreScopeHistorySql), StringComparison.Ordinal);
    }

    /// <summary>
    /// Təsdiq növbəsi YALNIZ <c>EVIDENCE_SUBMITTED</c> sətirlərindən ibarətdir və ƏN ÇOX
    /// gözləyən üstdədir — «kim sonuncu göndərdi» sırası erkən sübut göndərəni cavabsız qoyardı.
    /// </summary>
    [Fact]
    public void Tesdiq_Novbesi_Yalniz_Subut_Gozleyenleri_En_Cox_Gozleyen_Ustde_Qaytarir()
    {
        var sql = SupabaseTaskRepository.ListAwaitingReviewSql;

        Assert.Contains("t.status = 'EVIDENCE_SUBMITTED'", sql, StringComparison.Ordinal);
        // `submitted_at` NULLABLE-dır; NULLS LAST sətri növbənin sonuna atıb gözdən salardı.
        Assert.Contains("ORDER BY COALESCE(t.submitted_at, t.created_at)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NULLS LAST", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>store_id IS NULL</c> (şəbəkə-səviyyəli tapşırıq) üçün AYRICA şərt YOXDUR və olmamalıdır:
    /// <c>NULL = ANY(massiv)</c> nəticəsi <c>NULL</c>-dur, yəni belə sətir yalnız <c>AllStores</c>
    /// (massiv <c>NULL</c>) halında düşür. Əlavə <c>OR t.store_id IS NULL</c> yazılsaydı, filial
    /// meneceri şəbəkə tapşırığını «mənim filialımdır» kimi oxuyardı.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Sebeke_Seviyyeli_Tapsiriq_Filial_Menecerine_Sizmir(int index)
    {
        Assert.DoesNotContain("t.store_id IS NULL", TaskQueries()[index], StringComparison.Ordinal);
    }

    // ═════════════ Ümumi: parametrləşdirmə ═════════════ //

    /// <summary>
    /// Dörd sorğunun heç birində interpolyasiya qalığı yoxdur (CLAUDE.md: 100%
    /// parametrləşdirilmiş SQL). <c>BuildListActiveByStoreSql</c> interpolyasiya işlədir, lakin
    /// yalnız <c>information_schema</c>-dan oxunan SÜTUN ADLARI üçün — nəticə sətrində qalıq
    /// mötərizə olmamalıdır.
    /// </summary>
    [Fact]
    public void Dord_Sorgunun_Hec_Birinde_Interpolyasiya_Qaligi_Yoxdur()
    {
        foreach (var sql in AllThreeQueries())
            Assert.DoesNotContain("{", sql, StringComparison.Ordinal);
    }

    /// <summary>Tapşırıq sorğularında SQL-tərəfi sətir birləşdirməsi ÜMUMİYYƏTLƏ yoxdur.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Tapsiriq_Sorgularinda_Setir_Birlesdirmesi_Yoxdur(int index)
    {
        Assert.DoesNotContain("||", TaskQueries()[index], StringComparison.Ordinal);
    }

    /// <summary>
    /// İşçi sorğusundakı YEGANƏ <c>||</c> ad birləşdirməsidir (<c>first_name</c> +
    /// <c>last_name</c>) — layihədə onsuz da işlədilən naxış
    /// (<c>SupabaseMonthlyReportFactsProvider</c>). Süzgəc DƏYƏRLƏRİ — kirayəçi və filial —
    /// sətrə yapışdırılmır, parametrdir.
    /// </summary>
    [Fact]
    public void Filial_Isciler_Sorgusunda_Birlesdirme_Yalniz_Ad_Ucundur()
    {
        var sql = Squeeze(StoreEmployeesSql());

        Assert.Contains(
            "COALESCE(NULLIF(TRIM(COALESCE(e.first_name, '') || ' ' || COALESCE(e.last_name, '')), ''), e.id::text)",
            sql, StringComparison.Ordinal);
        // Ad ifadəsindən başqa `||` yoxdur: iki `||` = bir ifadədəki iki operator.
        Assert.Equal(2, sql.Split("||").Length - 1);
        // Süzgəclər parametrlə bağlanır, sətir kimi yapışdırılmır.
        Assert.Contains("= @tenantId", sql, StringComparison.Ordinal);
        Assert.Contains("= @storeId", sql, StringComparison.Ordinal);
    }

    // ═════════════ Parametr bağlanması: boş massiv «hamısı» DEYİL ═════════════ //

    /// <summary>
    /// <see cref="StoreScopeCategory.AllStores"/> → <c>@stores</c> <b>NULL</b> göndərilir
    /// (mağaza şərti yoxdur). Boş MASSİV göndərilsəydi lövhə həmişə boş qalardı.
    /// </summary>
    [Fact]
    public void AllStores_Scope_u_Magaza_Parametrini_NULL_Gonderir()
    {
        var cmd = BindStoreScope(StoreScope.AllStores(TenantScope.Create(Guid.NewGuid())));

        Assert.Equal(DBNull.Value, cmd.Parameters["@stores"].Value);
    }

    /// <summary>
    /// Mağaza-kəsimli scope → massiv DOLU göndərilir və kirayəçi parametri Root sentineli
    /// deyil, real UUID-dir.
    /// </summary>
    [Fact]
    public void Magaza_Kesimli_Scope_Massivi_Doldurur()
    {
        var tenant = Guid.NewGuid();
        var store = Guid.NewGuid();

        var cmd = BindStoreScope(StoreScope.SingleStore(TenantScope.Create(tenant), store));

        Assert.Equal(tenant, cmd.Parameters["@t"].Value);
        Assert.Equal(new[] { store }, Assert.IsType<Guid[]>(cmd.Parameters["@stores"].Value));
    }

    // ═════════════ Root fail-closed (DB-siz — guard sorğudan ƏVVƏLdir) ═════════════ //

    /// <summary>
    /// Root scope <b>istisna</b> ilə rədd edilir, boş siyahı ilə YOX. Root sessiyada şirkət
    /// hələ seçilməyibsə <c>ICurrentActorContext</c> məhz <see cref="TenantScope.Root"/>
    /// qaytarır — səssiz boş lövhə həmin vəziyyəti «filialda iş yoxdur» kimi göstərərdi.
    /// </summary>
    [Fact]
    public async Task Lovhe_Root_Scope_ile_Fail_Closed_Istisna_Atir()
    {
        var repo = new SupabaseTaskRepository(new UnreachableConfigManager(), NullLoggerFor<SupabaseTaskRepository>());
        var rootBoard = StoreScope.AllStores(TenantScope.Root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.ListForStoreScopeAsync(rootBoard, outstandingOnly: true));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.ListAwaitingReviewAsync(rootBoard));
    }

    [Fact]
    public async Task Filial_Isciler_Root_Scope_ile_Fail_Closed_Istisna_Atir()
    {
        var dir = new SupabaseEmployeeDirectory(new UnreachableConfigManager(), NullLoggerFor<SupabaseEmployeeDirectory>());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => dir.ListActiveByStoreAsync(TenantScope.Root, Guid.NewGuid()));
    }

    /// <summary>Boş filial ID «hər filial» demək DEYİL — tap-me-later marker-i rədd edilir.</summary>
    [Fact]
    public async Task Filial_Isciler_Bos_Store_Id_ni_Redd_Edir()
    {
        var dir = new SupabaseEmployeeDirectory(new UnreachableConfigManager(), NullLoggerFor<SupabaseEmployeeDirectory>());

        await Assert.ThrowsAsync<ArgumentException>(
            () => dir.ListActiveByStoreAsync(TenantScope.Create(Guid.NewGuid()), Guid.Empty));
    }

    /// <summary>
    /// DSN yoxdursa BOŞ SİYAHI qaytarılmır — port müqaviləsi. Boş siyahı «filiala menecer
    /// təyin edilməyib» / «filialda tapşırıq yoxdur» kimi oxunardı.
    /// </summary>
    [Fact]
    public async Task DSN_Yoxdursa_Bos_Siyahi_Deyil_Istisna_Qayidir()
    {
        var tenant = TenantScope.Create(Guid.NewGuid());
        var repo = new SupabaseTaskRepository(new UnreachableConfigManager(), NullLoggerFor<SupabaseTaskRepository>());
        var dir = new SupabaseEmployeeDirectory(new UnreachableConfigManager(), NullLoggerFor<SupabaseEmployeeDirectory>());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.ListForStoreScopeAsync(StoreScope.AllStores(tenant), outstandingOnly: true));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.ListAwaitingReviewAsync(StoreScope.AllStores(tenant)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => dir.ListActiveByStoreAsync(tenant, Guid.NewGuid()));
    }

    // ═════════════ Real Postgres (opt-in) ═════════════ //
    //
    // Sətir sabitləri sütun adlarının, cast-ların və `ANY(@stores::uuid[])` sintaksisinin
    // etibarlılığını sübut etmir — onu yalnız Postgres deyə bilər. DSN yoxdursa test erkən
    // qayıdır (`KioskHomeRepositorySqlShapeTests` ilə eyni strategiya).

    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Sorgu_Real_Postgres_de_Plan_Qurula_Bilir(int index)
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(AllThreeQueries()[index], conn);
        FillProbeParameters(cmd);
        await using var r = await cmd.ExecuteReaderAsync(CommandBehavior.SchemaOnly, CancellationToken.None);
        Assert.True(r.FieldCount > 0);
    }

    private static void FillProbeParameters(NpgsqlCommand cmd)
    {
        void Add(string name, NpgsqlDbType type, object value)
        {
            if (!cmd.CommandText.Contains(name, StringComparison.Ordinal)) return;
            cmd.Parameters.Add(name, type).Value = value;
        }

        Add("@t", NpgsqlDbType.Uuid, Guid.Empty);
        Add("@tenantId", NpgsqlDbType.Uuid, Guid.Empty);
        Add("@storeId", NpgsqlDbType.Uuid, Guid.Empty);
        Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid, Array.Empty<Guid>());
    }

    // ─────────────── köməkçilər ─────────────── //

    private static string[] TaskQueries() => new[]
    {
        SupabaseTaskRepository.ListForStoreScopeOutstandingSql,
        SupabaseTaskRepository.ListForStoreScopeHistorySql,
        SupabaseTaskRepository.ListAwaitingReviewSql,
    };

    /// <summary>Çoxsətirli SQL-i tək boşluqlu sətrə çevirir (sırf müqayisə üçün).</summary>
    private static string Squeeze(string sql) =>
        System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", " ").Trim();

    /// <summary>Parametr bağlanmasını sorğu icra etmədən yoxlamaq üçün.</summary>
    private static NpgsqlCommand BindStoreScope(StoreScope scope)
    {
        var cmd = new NpgsqlCommand(SupabaseTaskRepository.ListAwaitingReviewSql);
        SupabaseTaskRepository.AddStoreScope(cmd, scope);
        return cmd;
    }

    private static Microsoft.Extensions.Logging.ILogger<T> NullLoggerFor<T>() =>
        Microsoft.Extensions.Logging.Abstractions.NullLogger<T>.Instance;

    /// <summary>DSN-siz konfiqurasiya — adapter «bağlantı yoxdur» qoluna düşür.</summary>
    private sealed class UnreachableConfigManager : KompasOS.Core.Interfaces.IConfigManager
    {
        public Task<KompasOS.Core.Interfaces.KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasOS.Core.Interfaces.KompasConfig?>(null);

        public bool Exists => false;

        public string ConfigFilePath => "(test)";
    }
}
