using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / K-04 — audit-kritik cədvəllərdə <c>ON CONFLICT (id) DO UPDATE</c> artıq
/// ŞƏRTSİZ DEYİL.
///
/// <para>
/// <b>Nə üçün bu testlər sətir formasını yoxlayır:</b> qapı SQL-in içindədir və onu
/// SEMANTİK olaraq sınamaq üçün canlı Postgres lazımdır. Bu quraşdırmada baza İSTEHSALAT
/// bazasıdır (istifadəçinin qəti qərarı: bazaya heç nə edilmir — nə DDL, nə test sətri),
/// ona görə burada qapının MÖVCUDLUĞU və FORMASI kilidlənir: hansı statusların yekun
/// sayıldığı, hansı keçidlərin icazəli olduğu və qapının hər iki sorğu variantında eyni
/// qalması. Qapı silinsə və ya zəiflədilsə bu testlər dərhal sınır.
/// </para>
/// <para>
/// Yazının FAKTİKİ tətbiq olunub-olunmadığının yoxlanışı (<c>affected == 0</c> → istisna)
/// <see cref="AuditCriticalWriteConflictExceptionTests"/>-dədir.
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class AuditCriticalWriteConflictGateTests
{
    // ─────────────────── leave_requests ─────────────────── //

    [Fact]
    public void Leave_Save_Sorgusunda_DO_UPDATE_Sertsiz_DEYIL()
    {
        var sql = SupabaseLeaveRequestRepository.SaveSql;
        var conflict = ConflictClause(sql);

        // Qapı OLMASAYDI `DO UPDATE SET …` bloku `WHERE`-siz bitərdi — məhz K-04-ün qüsuru.
        Assert.Contains("WHERE", conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void Leave_Qapisi_YEKUN_Statuslari_Bloklayir()
    {
        var conflict = ConflictClause(SupabaseLeaveRequestRepository.SaveSql);

        // Canlı `leave_status` enum-unun yekun dəyərləri.
        Assert.Contains("NOT IN ('VERIFIED', 'CANCELLED')", conflict, StringComparison.Ordinal);
        // Açıq statuslar qapıda qara siyahıda OLMAMALIDIR — normal iş axını bloklanmır.
        Assert.DoesNotContain("NOT IN ('OUTSIDE'", conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void Leave_Qapisi_Saga_Kompensasiyasina_YOL_VERIR()
    {
        // `LeaveRequest.RevertVerification` VERIFIED sətri 🟡/⚠️ vəziyyətinə qaytarır və
        // `verified_*` sahələrini TƏMİZLƏYİR. Bu qol olmasaydı cərimə uğursuz olan halda
        // kompensasiya yazıla bilməz, icazə sətri isə yalançı «təsdiqlənmiş» qalardı.
        var conflict = ConflictClause(SupabaseLeaveRequestRepository.SaveSql);

        Assert.Contains("EXCLUDED.status::text IN ('PENDING_RETURN_VERIFICATION', 'TIMEOUT_ESCALATED')",
            conflict, StringComparison.Ordinal);
        Assert.Contains("EXCLUDED.verified_at IS NULL", conflict, StringComparison.Ordinal);
        Assert.Contains("EXCLUDED.verified_by IS NULL", conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void Leave_Kompensasiya_Qolu_CANCELLED_Setri_Ucun_ACILMIR()
    {
        // Ləğv tam geri dönməzdir — kompensasiya qolu yalnız `VERIFIED`-dən qayıdır.
        var conflict = ConflictClause(SupabaseLeaveRequestRepository.SaveSql);
        var branch = conflict[conflict.IndexOf("OR (", StringComparison.Ordinal)..];

        Assert.Contains("leave_requests.status::text = 'VERIFIED'", branch, StringComparison.Ordinal);
        Assert.DoesNotContain("'CANCELLED'", branch, StringComparison.Ordinal);
    }

    // ─────────────────── fines ─────────────────── //

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fine_Save_Sorgusunda_DO_UPDATE_Sertsiz_DEYIL(bool hasAttendanceColumn)
    {
        var conflict = ConflictClause(SupabaseFineRepository.SaveSqlFor(hasAttendanceColumn));
        Assert.Contains("WHERE", conflict, StringComparison.Ordinal);
        Assert.Contains(SupabaseFineRepository.SaveConflictGate.Trim(), conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void Fine_Qapisi_Nesri_Yalniz_PENDING_REVIEW_Setrine_Buraxir()
    {
        // İki nəzarətçi eyni cəriməni açır: biri «Sil», digəri «Nəşr et». İkinci yazı
        // birincinin qərarını ƏZMƏMƏLİDİR — `PUBLISHED` yalnız hələ `PENDING_REVIEW`
        // olan sətrə tətbiq oluna bilər.
        var gate = Normalize(SupabaseFineRepository.SaveConflictGate);

        Assert.Contains("EXCLUDED.status::text IN ('PUBLISHED', 'REVERSED', 'REDUCED') AND fines.status::text = 'PENDING_REVIEW'",
            gate, StringComparison.Ordinal);
    }

    [Fact]
    public void Fine_Qapisi_Nesrden_Sonraki_Legvi_Icazeli_Sayir()
    {
        // `Fine.Reverse` domendə YALNIZ `Published` sətrə icazə verir — qapı eyni qaydanı
        // DB tərəfində təkrarlayır (etiraz nəticəsi və idarə qərarı bloklanmamalıdır).
        var gate = Normalize(SupabaseFineRepository.SaveConflictGate);

        Assert.Contains("EXCLUDED.status::text IN ('REVERSED', 'REDUCED') AND fines.status::text = 'PUBLISHED'",
            gate, StringComparison.Ordinal);
    }

    [Fact]
    public void Fine_Qapisi_Ixrac_Mohurunu_Yalniz_Ixrac_Edile_Bilen_Statuslara_Buraxir()
    {
        // `FineStatusExtensions.Exportable` = { Published, Reduced }. Ləğv edilmiş sətrə
        // ixrac dövrü möhürlənsəydi növbəti hesabat onu «kəsilmiş» sayardı.
        var gate = Normalize(SupabaseFineRepository.SaveConflictGate);

        Assert.Contains("EXCLUDED.status = fines.status", gate, StringComparison.Ordinal);
        Assert.Contains("fines.status::text IN ('PUBLISHED', 'REDUCED')", gate, StringComparison.Ordinal);
        Assert.Contains("fines.exported_period IS NULL", gate, StringComparison.Ordinal);
        Assert.Contains("EXCLUDED.exported_period IS NOT NULL", gate, StringComparison.Ordinal);
    }

    [Fact]
    public void Fine_Qapisinda_REVERSED_Setir_Hec_Bir_Qolda_ONCEKI_Veziyyet_Kimi_Gorunmur()
    {
        // Ləğv geri dönməzdir: heç bir icazəli keçid `fines.status = 'REVERSED'` şərtindən
        // başlamır. Bu iddia sətir üzərində yoxlanılır ki, qapıya sonradan belə bir qol
        // əlavə edilməsi sükutla keçməsin.
        var gate = Normalize(SupabaseFineRepository.SaveConflictGate);

        Assert.DoesNotContain("fines.status::text = 'REVERSED'", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("fines.status::text IN ('REVERSED'", gate, StringComparison.Ordinal);
    }

    [Fact]
    public void Fine_Qapisi_Her_Iki_Sorgu_Variantinda_EYNIDIR()
    {
        // Miqrasiyadan əvvəl/sonra konkurrensiya davranışı SÜKUTLA dəyişməməlidir.
        Assert.Equal(
            ConflictClause(SupabaseFineRepository.SaveSqlFor(false)),
            ConflictClause(SupabaseFineRepository.SaveSqlFor(true)));
    }

    // ─────────────────── Real Postgres (opt-in, YAZMIR) ─────────────────── //
    //
    // Sətir sabitləri SQL-in DÜZGÜNLÜYÜNÜ sübut etmir: `ON CONFLICT … DO UPDATE … WHERE`
    // bəndinin sintaksisi və `EXCLUDED`/enum tip uyğunluğu yalnız Postgres tərəfindən
    // təsdiqlənə bilər. `NpgsqlCommand.PrepareAsync` serverə YALNIZ `Parse` mesajı göndərir —
    // sorğu PLANLAŞDIRILIR, LAKİN İCRA OLUNMUR, yəni heç bir sətir yazılmır/oxunmur.
    // Bu, canlı bazaya toxunmadan sintaksisi yoxlamağın yeganə yoludur.
    // DSN yoxdursa test erkən qayıdır (`SupabaseFineRepositorySchemaShapeTests` ilə eyni strategiya).

    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    [Fact]
    public async Task Leave_Save_Sorgusu_Real_Postgres_de_PARSE_Olunur()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;
        await AssertParsesAsync(SupabaseLeaveRequestRepository.SaveSql);
    }

    [Fact]
    public async Task Fine_Save_Sorgusu_Real_Postgres_de_PARSE_Olunur()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;
        await AssertParsesAsync(SupabaseFineRepository.SaveSqlFor(false));
    }

    private static async Task AssertParsesAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        // Parametr tipləri Parse üçün lazımdır; dəyər GÖNDƏRİLMİR (icra yoxdur).
        foreach (var name in ParameterNames(sql))
            cmd.Parameters.Add(new NpgsqlParameter(name, DBNull.Value));
        await cmd.PrepareAsync();
    }

    private static IEnumerable<string> ParameterNames(string sql) =>
        System.Text.RegularExpressions.Regex.Matches(sql, @"@([A-Za-z_][A-Za-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal);

    // ─────────────────── köməkçilər ─────────────────── //

    private static string ConflictClause(string sql) =>
        sql[sql.IndexOf("DO UPDATE SET", StringComparison.Ordinal)..];

    /// <summary>Şərh sətirlərini atır, boşluqları bir boşluğa yığır — iddia yalnız SQL
    /// məntiqinə baxsın, girinti/şərh redaktəsinə yox.</summary>
    private static string Normalize(string sql) =>
        string.Join(' ', sql
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => !line.StartsWith("--", StringComparison.Ordinal))
            .SelectMany(line => line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries)));
}
