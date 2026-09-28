using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Kiosk «İşçi Ana Ekranı» kartlarını qidalandıran ALTI sorğunun FORMASI.
/// <para>
/// <b>Niyə sətir üzərində test:</b> bu sorğular canlı Postgres olmadan icra oluna bilmir, lakin
/// onların ən kritik xassələri — tenant süzgəcinin MÖVCUDLUĞU, sahiblik süzgəci (işçi/mağaza),
/// N+1-in OLMAMASI və parametrləşdirmə — sorğu mətnindən oxunur. Bir <c>WHERE</c> sətrinin
/// təsadüfən silinməsi burada dərhal görünür; canlı DB testi isə yalnız CI-da DSN olanda işləyir.
/// </para>
/// <para>
/// <b>Kontekst:</b> həmin altı kart əvvəl ya boş idi, ya da uydurma rəqəm göstərirdi. Real
/// mənbəyə keçid iki əks istiqamətli risk gətirir — (a) başqasının/başqa tenant-ın sətrini
/// göstərmək, (b) mövcud sətri gizlədib işçini xəbərsiz qoymaq. Aşağıdakı hallar birincisini
/// kilidləyir; ikincisi port müqavilələrindəki <c>NotSupportedException</c> ilə qorunur
/// (bax <c>KompasOS.Core.Tests.KioskHomePortContractTests</c>).
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class KioskHomeRepositorySqlShapeTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    /// <summary>Tenant süzgəcinin kanonik forması: Root scope-da parametr NULL göndərilir və
    /// süzgəc ötürülür, adi scope-da isə sərt filter işləyir.</summary>
    private static void AssertTenantFiltered(string sql, string alias)
    {
        Assert.Contains($"(@t::uuid IS NULL OR {alias}.tenant_id = @t)", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 1) Tapşırıqlar ─────────────────── //

    [Fact]
    public void Tasks_Sorgusu_Tenant_Ve_Assignee_Uzre_Suzulur()
    {
        var sql = SupabaseTaskRepository.ListOpenForAssigneeSql;

        AssertTenantFiltered(sql, "t");
        Assert.Contains("t.assignee_id = @assignee", sql, StringComparison.Ordinal);
        // Bağlanmış tapşırıq kartda görünməməlidir; `EVIDENCE_SUBMITTED` isə QALIR —
        // «təsdiq gözləyir» bitmiş demək deyil.
        Assert.Contains("t.status NOT IN ('APPROVED', 'CANCELLED')", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("EVIDENCE_SUBMITTED", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Tasks_Sorgusu_Subutlari_ARRAY_Alt_Sorgusu_Ile_Oxuyur_N_Plus_1_Yoxdur()
    {
        var sql = SupabaseTaskRepository.ListOpenForAssigneeSql;

        // Tapşırıq başına ayrıca `SELECT ... FROM task_evidence` göndərilsəydi, 30 tapşırıq
        // 31 gediş-gəliş edərdi. ARRAY alt-sorğusu hamısını bir sətirdə gətirir.
        Assert.Contains("ARRAY(SELECT ev.file_url", sql, StringComparison.Ordinal);
        Assert.Contains("FROM kompasos.task_evidence ev", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 2) Xallar ─────────────────── //

    [Fact]
    public void Points_Sorgusu_Bir_Aqreqatdir_Ve_Ucunu_Birden_Qaytarir()
    {
        var sql = SupabasePointsEntryRepository.CardSummarySql;

        // Balans, aylıq delta və mükafat hədəfi TƏK sorğudadır: ayrı-ayrı sorğular üç
        // gediş-gəliş və aralarında yazılan sətirdən doğan tutarsızlıq demək olardı.
        Assert.Contains("WITH ledger AS", sql, StringComparison.Ordinal);
        Assert.Contains("held AS", sql, StringComparison.Ordinal);
        Assert.Contains("AS next_reward_cost", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Points_Sorgusu_Her_Uc_Cedvelde_Tenant_Ve_Isci_Uzre_Suzulur()
    {
        var sql = SupabasePointsEntryRepository.CardSummarySql;

        AssertTenantFiltered(sql, "l");    // points_ledger
        AssertTenantFiltered(sql, "rr");   // reward_redemptions
        AssertTenantFiltered(sql, "rw");   // rewards
        Assert.Contains("l.employee_id = @employee", sql, StringComparison.Ordinal);
        Assert.Contains("rr.employee_id = @employee", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Points_Balansi_REVERSED_Setirleri_Cixarir_Ve_Kumulyativdir()
    {
        var sql = SupabasePointsEntryRepository.CardSummarySql;

        // `CORRECTED` QALIR — artıq düzəldilmiş dəyərlə sayılır (bölmə 6); yalnız `REVERSED` çıxır.
        Assert.Contains("l.status <> 'REVERSED'", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("l.status <> 'CORRECTED'", sql, StringComparison.Ordinal);
        // Sahibin qaydası (2026-09-28): xal aydan-aya köçür — balans heç bir dövrə süzülmür.
        // Süzgəc qayıtsa 1 Yanvar / 1 İyul-da yığılmış xal görünməz olardı.
        Assert.DoesNotContain("period_start", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@periodStart", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Kartin_Balansi_Hediyye_Sorgusunun_Yoxladigi_Balansla_Eyni_Qaydadir()
    {
        // Kart bir rəqəm, sorğu başqa rəqəm yoxlasaydı işçi «20 xalım var» görüb 20 xallıq
        // hədiyyəni istəyə bilməzdi (və ya əksinə). İki sorğu eyni süzgəcləri daşımalıdır.
        var card = SupabasePointsEntryRepository.CardSummarySql;
        var redeem = SupabaseRewardRedemptionRepository.AvailablePointsSql;
        foreach (var fragment in new[]
                 {
                     "l.status <> 'REVERSED'",
                     "rr.status IN ('REQUESTED', 'APPROVED', 'FULFILLED')",
                 })
        {
            Assert.Contains(fragment, card, StringComparison.Ordinal);
            Assert.Contains(fragment, redeem, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("period_start", redeem, StringComparison.Ordinal);
        Assert.DoesNotContain("created_at", redeem, StringComparison.Ordinal);
    }

    [Fact]
    public void Points_Bloklanmis_Xallar_Yalniz_Xali_Tutan_Statuslardir()
    {
        var sql = SupabasePointsEntryRepository.CardSummarySql;

        // `REJECTED` xalı GERİ AÇIR — siyahıda olmamalıdır, əks halda rədd edilmiş mükafat
        // sorğusu işçinin balansını əbədi bloklayardı.
        Assert.Contains("rr.status IN ('REQUESTED', 'APPROVED', 'FULFILLED')", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("'REJECTED'", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Points_Balansi_Menfi_Olmur()
    {
        // Kataloq qiyməti sorğu göndərildikdən SONRA qalxsa bloklanmış cəm qazanılandan çox
        // görünə bilər — mənfi balans göstərmək əvəzinə 0-a məhdudlaşdırılır (Python ilə eyni).
        Assert.Contains("GREATEST(l.earned - h.held, 0)", SupabasePointsEntryRepository.CardSummarySql,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Points_Ay_Serhedleri_SQL_de_Hesablanmir_Iki_Parametr_Ile_Verilir()
    {
        var sql = SupabasePointsEntryRepository.CardSummarySql;

        // `+ INTERVAL '1 month'` SQL-də olsaydı sərhəd sessiya saat qurşağından asılı olardı
        // və eyni işçi iki terminalda fərqli «bu ay» rəqəmi görə bilərdi.
        Assert.DoesNotContain("INTERVAL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("l.created_at >= @monthStart AND l.created_at < @nextMonth", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 3) Növbə təhvili qeydləri ─────────────────── //

    [Fact]
    public void Handoff_Sorgusu_Tenant_Ve_Magaza_Uzre_Suzulur()
    {
        var sql = SupabaseShiftHandoffNoteRepository.ListOpenForStoreSql;

        AssertTenantFiltered(sql, "n");
        // Təhvil qeydi MAĞAZANIN növbə sırasına aiddir — mağaza süzgəci olmadan başqa
        // filialın kassa vəziyyəti sızardı.
        Assert.Contains("n.store_id = @store", sql, StringComparison.Ordinal);
        Assert.Contains("n.acknowledged_at IS NULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Handoff_Gorunme_Penceresi_SQL_de_YOXDUR()
    {
        var sql = SupabaseShiftHandoffNoteRepository.ListOpenForStoreSql;

        // Pəncərə Root parametridir (`SHIFT_HANDOFF_VISIBILITY_HOURS`) və hər oxunuşda
        // yenidən tətbiq olunur — SQL-ə köçürülsəydi eyni qayda İKİ yerdə yaşayardı və
        // hədd dəyişəndə köhnə qeydlər sükutla köhnə qaydaya tabe qalardı.
        Assert.DoesNotContain("created_at >", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@hours", sql, StringComparison.Ordinal);
        // Tavan PARAMETRDİR — sətir birləşdirməklə qurulan LIMIT dinamik SQL olardı.
        Assert.Contains("LIMIT @limit", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 3b) Növbə təhvili — YAZMA yolu (K-17 qalığı) ─────────────────── //

    /// <summary>
    /// Sütun adları canlı sxemlə (<c>kompasos.shift_handoff_notes</c>) hərfbəhərf üst-üstə
    /// düşməlidir — səhv ad yalnız icra anında 42703 ilə görünərdi, yəni işçinin yazdığı
    /// təhvil qeydi ekranda «yazılmadı» kimi qayıdardı.
    /// <para>
    /// <c>sync_status</c> siyahıda YOXDUR: DB defoltu (<c>'SYNCED'</c>) tətbiq olunur; onu
    /// buradan yazmaq offline buferin sahəsinə girmək olardı.
    /// </para>
    /// </summary>
    [Fact]
    public void Handoff_Insert_Sutunlari_Canli_Sxemle_Uygundur()
    {
        var sql = SupabaseShiftHandoffNoteRepository.InsertSql;

        Assert.Contains("INSERT INTO kompasos.shift_handoff_notes", sql, StringComparison.Ordinal);
        Assert.Contains(
            "(id, tenant_id, store_id, author_employee_id, note, work_date, created_at)",
            sql, StringComparison.Ordinal);
        Assert.DoesNotContain("sync_status", sql, StringComparison.Ordinal);
        // Bütün dəyərlər PARAMETRDİR — sətir birləşdirməsi ilə qurulan SQL layihədə qadağandır.
        Assert.Contains("(@id, @t, @store, @author, @note, @workDate, @createdAt)", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Upsert QADAĞANDIR.</b> <c>ON CONFLICT (id) DO UPDATE</c> qəbul faktının
    /// (<c>acknowledged_by/at</c>) üzərinə yazılmasına yol açardı — audit-kritik sətirdə
    /// last-write-wins (CLAUDE.md).
    /// </summary>
    [Fact]
    public void Handoff_Insert_Upsert_Deyil()
    {
        Assert.DoesNotContain("ON CONFLICT", SupabaseShiftHandoffNoteRepository.InsertSql,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Qəbul ŞƏRTİ UPDATE-dir: kiosk paylaşılan terminaldır və eyni qeydi iki işçi eyni anda
    /// qəbul edə bilər. <c>acknowledged_at IS NULL</c> şərti olmasaydı, ikinci qəbul birincinin
    /// üzərinə yazardı və «kim təhvil aldı» sualının cavabı sükutla dəyişərdi.
    /// </summary>
    [Fact]
    public void Handoff_Qebul_Serti_UPDATE_dir_Ve_Tenant_Uzre_Suzulur()
    {
        var sql = SupabaseShiftHandoffNoteRepository.AcknowledgeSql;

        Assert.Contains("UPDATE kompasos.shift_handoff_notes", sql, StringComparison.Ordinal);
        Assert.Contains("acknowledged_at IS NULL", sql, StringComparison.Ordinal);
        // «Öz qeydini özü qəbul edə bilməz» qaydasının DB güzgüsü (qayda aqreqatdadır).
        Assert.Contains("author_employee_id <> @emp", sql, StringComparison.Ordinal);
        Assert.Contains("(@t::uuid IS NULL OR tenant_id = @t)", sql, StringComparison.Ordinal);
        // Qəbul CÜTÜ birlikdə yazılır — `chk_handoff_ack` güzgüsü.
        Assert.Contains("acknowledged_by = @emp", sql, StringComparison.Ordinal);
        Assert.Contains("acknowledged_at = @at", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Handoff_Tek_Qeyd_Sorgusu_Tenant_Uzre_Suzulur()
    {
        var sql = SupabaseShiftHandoffNoteRepository.GetByIdSql;

        AssertTenantFiltered(sql, "n");
        Assert.Contains("n.id = @id", sql, StringComparison.Ordinal);
        // Tək qeyd sorğusu qəbul edilmişi DƏ qaytarır: «artıq qəbul edilib» ilə «belə qeyd
        // yoxdur» fərqli cavablardır və ekranda fərqli oxunmalıdır.
        Assert.DoesNotContain("acknowledged_at IS NULL", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 4) Filial köçürmə sorğusu ─────────────────── //

    [Fact]
    public void Transfer_Sorgusu_Yalniz_AÇIQ_Sorgunu_Isciye_Bagli_Qaytarir()
    {
        var sql = SupabaseEmployeeTransferRepository.FindOpenForEmployeeSql;

        AssertTenantFiltered(sql, "r");
        Assert.Contains("r.employee_id = @e", sql, StringComparison.Ordinal);
        // «Açıq» = qərar ALMAMIŞ. Qərar almış sorğunu qaytarmaq use case-də ikinci sorğunu
        // yanlış bloklardı (`TransferOutcome.AlreadyOpen`).
        Assert.Contains("r.status::text = 'PENDING_APPROVAL'", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 5) Açıq növbələr ─────────────────── //

    [Fact]
    public void OpenShift_Sorgusu_Tenant_Magaza_Ve_Tarix_Uzre_Suzulur()
    {
        var sql = SupabaseOpenShiftRepository.ListOpenSql;

        AssertTenantFiltered(sql, "p");
        // Massiv PARAMETRİ — `IN (...)` siyahısı sətir birləşdirməklə qurulsaydı bu, layihədə
        // qadağan olunmuş dinamik SQL olardı.
        Assert.Contains("p.store_id = ANY(@stores)", sql, StringComparison.Ordinal);
        Assert.Contains("p.shift_date >= @from", sql, StringComparison.Ordinal);
        Assert.Contains("p.status = 'OPEN'", sql, StringComparison.Ordinal);
    }

    // ─────────────────── 6) Elanlar ─────────────────── //

    /// <summary>İki sxem variantı da (002 miqrasiyası icra edilib/edilməyib) EYNİ təhlükəsizlik
    /// şərtlərini daşımalıdır — tarix sütunlarının olmaması store-scoping-i zəiflətməməlidir.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Announcements_Sorgusu_Tenant_Aktivlik_Ve_Store_Scoping_Tetbiq_Edir(bool hasDateRange)
    {
        var sql = SupabaseAnnouncementRepository.ListActiveSqlFor(hasDateRange);

        AssertTenantFiltered(sql, "a");
        Assert.Contains("a.is_active", sql, StringComparison.Ordinal);
        // `ALL` hər mağazada görünür; `STORE_LIST` yalnız hədəfə uyğun olanda —
        // `@store` NULL olanda (mağazaya bağlanmamış terminal) STORE_LIST GİZLƏNİR.
        Assert.Contains("a.scope = 'ALL'", sql, StringComparison.Ordinal);
        Assert.Contains("@store::uuid IS NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("tf.store_id = @store", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Announcements_Gorunme_Penceresi_Sifir_Olanda_Serhedsizdir(bool hasDateRange)
    {
        var sql = SupabaseAnnouncementRepository.ListActiveSqlFor(hasDateRange);

        // Aqreqatdakı `IsWithinVisibilityWindow` ilə EYNİ qayda: Root həddi sıfırlasa sistem
        // elanları tamamilə gizlətməməlidir. İki qat bir-birinə zidd nəticə verməməlidir.
        Assert.Contains("@days <= 0 OR", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Announcements_Hedef_Magazalari_ARRAY_Alt_Sorgusu_Ile_Oxuyur_N_Plus_1_Yoxdur(bool hasDateRange)
    {
        var sql = SupabaseAnnouncementRepository.ListActiveSqlFor(hasDateRange);

        Assert.Contains("ARRAY(SELECT tg.store_id", sql, StringComparison.Ordinal);
        Assert.Contains("FROM kompasos.announcement_targets tg", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// 002 miqrasiyası İCRA EDİLMƏYƏNDƏ sorğu <c>starts_on</c>/<c>ends_on</c> sütunlarına
    /// TOXUNMAMALIDIR — əks halda <c>42703 column does not exist</c> bütün elan kartını
    /// çökdürərdi. Sütunlar SİYAHIDAN ÇIXARILMIR, <c>NULL::date</c> ilə əvəzlənir ki,
    /// <c>ReadAnnouncement</c>-un ordinal sırası sürüşməsin.
    /// </summary>
    [Fact]
    public void Announcements_Migrasiyasiz_Sxemde_Tarix_Sutunlarina_Toxunmur()
    {
        var sql = SupabaseAnnouncementRepository.ListActiveSqlFor(hasDateRange: false);

        Assert.DoesNotContain("a.starts_on", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("a.ends_on", sql, StringComparison.Ordinal);
        Assert.Contains(SupabaseAnnouncementRepository.DateRangeMissingExpr, sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Miqrasiya İCRA EDİLƏNDƏ hər iki uc DAXİL (<c>&lt;=</c> / <c>&gt;=</c>) və
    /// <c>NULL</c> = həddsiz — aqreqatdakı <c>IsWithinDateRange</c> ilə eyni qayda.
    /// </summary>
    [Fact]
    public void Announcements_Tarix_Araligi_Her_Iki_Ucu_Daxil_Edir_Ve_NULL_Hedsizdir()
    {
        var sql = SupabaseAnnouncementRepository.ListActiveSqlFor(hasDateRange: true);

        Assert.Contains("a.starts_on IS NULL OR a.starts_on <= @today", sql, StringComparison.Ordinal);
        Assert.Contains("a.ends_on   IS NULL OR a.ends_on   >= @today", sql, StringComparison.Ordinal);
    }

    // ─────────────────── Ümumi: parametrləşdirmə ─────────────────── //

    [Fact]
    public void Alti_Sorgunun_Hec_Birinde_Formatlanmis_Deyer_Yoxdur()
    {
        // Sabit sətirlərdə interpolyasiya izi (`{`) və ya sitat içində UUID olsaydı, bu,
        // sətir birləşdirilmiş SQL demək olardı (CLAUDE.md: 100% parametrləşdirilmiş sorğu).
        foreach (var sql in AllCardQueries())
        {
            Assert.DoesNotContain("{", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("' ||", sql, StringComparison.Ordinal);
        }
    }

    private static string[] AllCardQueries() => new[]
    {
        SupabaseTaskRepository.ListOpenForAssigneeSql,
        SupabasePointsEntryRepository.CardSummarySql,
        SupabaseShiftHandoffNoteRepository.ListOpenForStoreSql,
        SupabaseEmployeeTransferRepository.FindOpenForEmployeeSql,
        SupabaseOpenShiftRepository.ListOpenSql,
        // 002 miqrasiyasız variant seçilir: canlı Postgres testi (aşağıda, opt-in) miqrasiya
        // icra edilməmiş bazada da işləməlidir. Miqrasiyalı variantın forması yuxarıdakı
        // sətir testləri ilə kilidlənir.
        SupabaseAnnouncementRepository.ListActiveSqlFor(hasDateRange: false),
    };

    // ─────────────────── Real Postgres (opt-in) ─────────────────── //
    //
    // Sətir sabitləri SQL-in DÜZGÜNLÜYÜNÜ sübut etmir — sütun adlarının, cast-ların və
    // `FILTER (WHERE ...)` sintaksisinin etibarlılığını yalnız Postgres deyə bilər.
    // DSN yoxdursa test erkən qayıdır (`SupabaseFineRepositorySchemaShapeTests` ilə eyni strategiya).

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Sorgu_Real_Postgres_de_Plan_Qurula_Bilir(int index)
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();
        // `LIMIT 0` + hazırlama: sətir oxunmur, yalnız sorğunun sxemə uyğunluğu yoxlanılır,
        // yəni test məlumat mövcudluğundan asılı olmur.
        await using var cmd = new NpgsqlCommand(AllCardQueries()[index], conn);
        FillProbeParameters(cmd);
        await using var r = await cmd.ExecuteReaderAsync(CommandBehavior.SchemaOnly, CancellationToken.None);
        Assert.True(r.FieldCount > 0);
    }

    /// <summary>Prob üçün neytral dəyərlər — sətir oxunmadığı üçün nəticəyə təsir etmir,
    /// yalnız parametr tipləri sorğunun hazırlanmasını mümkün edir.</summary>
    private static void FillProbeParameters(NpgsqlCommand cmd)
    {
        void Add(string name, NpgsqlTypes.NpgsqlDbType type, object value)
        {
            if (!cmd.CommandText.Contains(name, StringComparison.Ordinal)) return;
            cmd.Parameters.Add(name, type).Value = value;
        }

        Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid, Guid.Empty);
        Add("@e", NpgsqlTypes.NpgsqlDbType.Uuid, Guid.Empty);
        Add("@assignee", NpgsqlTypes.NpgsqlDbType.Uuid, Guid.Empty);
        Add("@employee", NpgsqlTypes.NpgsqlDbType.Uuid, Guid.Empty);
        Add("@store", NpgsqlTypes.NpgsqlDbType.Uuid, Guid.Empty);
        Add("@stores", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid, Array.Empty<Guid>());
        Add("@from", NpgsqlTypes.NpgsqlDbType.Date, new DateOnly(2026, 1, 1));
        Add("@periodStart", NpgsqlTypes.NpgsqlDbType.Date, new DateOnly(2026, 1, 1));
        Add("@monthStart", NpgsqlTypes.NpgsqlDbType.TimestampTz, DateTimeOffset.UnixEpoch);
        Add("@nextMonth", NpgsqlTypes.NpgsqlDbType.TimestampTz, DateTimeOffset.UnixEpoch);
        Add("@now", NpgsqlTypes.NpgsqlDbType.TimestampTz, DateTimeOffset.UnixEpoch);
        Add("@days", NpgsqlTypes.NpgsqlDbType.Integer, 0);
        Add("@limit", NpgsqlTypes.NpgsqlDbType.Integer, 1);
    }
}
