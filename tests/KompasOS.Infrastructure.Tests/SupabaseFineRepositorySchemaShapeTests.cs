using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <c>fines.attendance_record_id</c> sütunu OPSİONALDIR — o,
/// <c>installer/migrations/001-late-arrival-fine.sql</c> ilə gəlir və həmin miqrasiya GERİ
/// QAYTARILMAYAN produksiya dəyişikliyi olduğu üçün istifadəçi onu ÖZ vaxtında icra edir.
/// <para>
/// Bu sinif sorğu FORMASINI kilidləyir: proqram miqrasiyadan ƏVVƏL də oxuya bilməlidir
/// (işə gecikmə cəriməsi olmadan), SONRA isə kod dəyişikliyi olmadan tam funksiyaya keçməlidir.
/// </para>
/// <para>
/// <b>Ən kritik invariant:</b> <see cref="SupabaseFineRepository.ReadFine"/> ORDİNAL-bağlıdır
/// (<c>r.GetGuid(23)</c>). Sütun yoxdursa siyahıdan ÇIXARILMIR, yerinə <c>NULL::uuid</c> seçilir —
/// əks halda ordinal sıra sürüşər və hər sahə bir sütun səhv oxunardı (cərimə məbləği/statusu
/// qarışardı). Aşağıdakı «yalnız bu ifadə ilə fərqlənir» testi bunu struktur olaraq sübut edir.
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class SupabaseFineRepositorySchemaShapeTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    /// <summary><see cref="SupabaseFineRepository.ReadFine"/>-ın oxuduğu ƏN BÖYÜK ordinal + 1.</summary>
    private const int ExpectedColumnCount = 24;

    // ─────────────────── OXU sorğusunun forması ─────────────────── //

    [Fact]
    public void Sutun_Yoxdursa_NULL_uuid_Secilir_Ve_Hemin_Ada_Alias_Verilir()
    {
        var sql = SupabaseFineRepository.SelectColumnsFor(hasAttendanceColumn: false);

        Assert.Contains("NULL::uuid AS attendance_record_id", sql, StringComparison.Ordinal);
        // Mövcud olmayan sütuna İSTİNAD qalmamalıdır — qalsaydı `42703` yenə atılardı.
        Assert.DoesNotContain("f.attendance_record_id", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Sutun_Varsa_Faktiki_Sutun_Secilir()
    {
        var sql = SupabaseFineRepository.SelectColumnsFor(hasAttendanceColumn: true);

        Assert.Contains("f.attendance_record_id", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NULL::uuid", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Iki_Variant_YALNIZ_Bu_Ifade_Ile_Ferqlenir_Ordinal_Sira_Sabitdir()
    {
        // ORDİNAL SABİTLİYİNİN SÜBUTU: sütunsuz variantdakı `NULL::uuid AS …` ifadəsini
        // sütunlu variantın ifadəsi ilə əvəz etsək, sətirlər BAYT-BAYT eyni olmalıdır.
        // Yəni fərq YALNIZ həmin bir mövqedədir — nə əvvəldə, nə sonda başqa fərq var,
        // deməli sütun sayı və sırası hər iki halda eynidir.
        var without = SupabaseFineRepository.SelectColumnsFor(false);
        var with = SupabaseFineRepository.SelectColumnsFor(true);

        var normalized = without.Replace(
            SupabaseFineRepository.AttendanceColumnMissingExpr,
            SupabaseFineRepository.AttendanceColumnPresentExpr,
            StringComparison.Ordinal);

        Assert.Equal(with, normalized);
        Assert.NotEqual(with, without);   // əks halda test heç nə sübut etmirdi
    }

    [Fact]
    public void Her_Iki_Variant_Eyni_Cedvelden_Ve_has_open_appeal_Ile_Oxuyur()
    {
        foreach (var sql in new[]
                 {
                     SupabaseFineRepository.SelectColumnsFor(false),
                     SupabaseFineRepository.SelectColumnsFor(true),
                 })
        {
            Assert.Contains("FROM kompasos.fines f", sql, StringComparison.Ordinal);
            Assert.Contains("AS has_open_appeal", sql, StringComparison.Ordinal);
        }
    }

    // ─────────────────── YAZI sorğusunun forması ─────────────────── //

    [Fact]
    public void Sutun_Yoxdursa_INSERT_Onu_Umumiyyetle_Qeyd_Etmir()
    {
        var sql = SupabaseFineRepository.SaveSqlFor(hasAttendanceColumn: false);

        // Oxu yolundan FƏRQLİ qərar: INSERT-də ordinal problemi yoxdur (parametrlər adla
        // bağlanır), ona görə sütun sadəcə siyahıdan çıxarılır.
        Assert.DoesNotContain("attendance_record_id", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@attendanceRecordId", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Sutun_Varsa_INSERT_Onu_Yazir_Amma_ON_CONFLICT_Yenilemir()
    {
        var sql = SupabaseFineRepository.SaveSqlFor(hasAttendanceColumn: true);

        Assert.Contains("attendance_record_id", sql, StringComparison.Ordinal);
        Assert.Contains("@attendanceRecordId", sql, StringComparison.Ordinal);

        // `leave_request_id` kimi DƏYİŞMƏZ bağdır: mövcud cərimənin sübut mənbəyi
        // ON CONFLICT ilə yenidən yazılmamalıdır.
        var conflictClause = sql[sql.IndexOf("DO UPDATE SET", StringComparison.Ordinal)..];
        Assert.DoesNotContain("attendance_record_id", conflictClause, StringComparison.Ordinal);
    }

    [Fact]
    public void Iki_INSERT_Varianti_Eyni_ON_CONFLICT_Bendini_Dasiyir()
    {
        // Yalnız sütun/parametr siyahısı fərqlənməlidir — yenilənən sahələr eyni qalmalıdır,
        // əks halda miqrasiyadan əvvəl/sonra YENİLƏMƏ davranışı sükutla dəyişərdi.
        static string Conflict(string sql) => sql[sql.IndexOf("DO UPDATE SET", StringComparison.Ordinal)..];

        Assert.Equal(
            Conflict(SupabaseFineRepository.SaveSqlFor(false)),
            Conflict(SupabaseFineRepository.SaveSqlFor(true)));
    }

    // ─────────────────── Real Postgres (opt-in) ─────────────────── //
    //
    // Sətir sabitləri SQL-in DÜZGÜNLÜYÜNÜ sübut etmir — `NULL::uuid AS …` variantı sintaksis
    // baxımından etibarlıdırmı və ordinal sayı HƏQİQƏTƏN 24-dürmü, yalnız Postgres deyə bilər.
    // DSN yoxdursa test erkən qayıdır (fayldakı digər testlərlə eyni skip strategiyası).

    [Fact]
    public async Task Sutunsuz_Variant_Real_Postgres_de_Icra_Olunur_Ve_24_Sutun_Qaytarir()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;
        await AssertShapeAsync(SupabaseFineRepository.SelectColumnsFor(false));
    }

    [Fact]
    public async Task Sutunlu_Variant_Real_Postgres_de_Icra_Olunur_Ve_24_Sutun_Qaytarir()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();
        // Miqrasiya hələ icra olunmayıbsa bu variant onsuz da işlədilməyəcək — testi
        // UĞURSUZ etmək yanlış siqnal olardı.
        if (!await SupabaseFineRepository.ProbeAttendanceColumnAsync(conn, CancellationToken.None)) return;

        await AssertShapeAsync(SupabaseFineRepository.SelectColumnsFor(true));
    }

    /// <summary><c>LIMIT 0</c>: sətir oxunmur, yalnız nəticə sxemi yoxlanılır —
    /// test məlumat mövcudluğundan asılı olmur.</summary>
    private static async Task AssertShapeAsync(string selectSql)
    {
        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(selectSql + " LIMIT 0", conn);
        await using var r = await cmd.ExecuteReaderAsync();

        Assert.Equal(ExpectedColumnCount, r.FieldCount);
        // `ReadFine` məhz bu ordinalı oxuyur — ad yoxlaması sürüşməni dərhal aşkarlayır.
        Assert.Equal("attendance_record_id", r.GetName(ExpectedColumnCount - 1));
        Assert.Equal("has_open_appeal", r.GetName(ExpectedColumnCount - 2));
    }
}
