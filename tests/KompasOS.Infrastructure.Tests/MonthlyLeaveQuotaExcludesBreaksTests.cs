using System;
using System.IO;
using System.Text;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// AYLIQ 4 SAAT ≠ GÜNLÜK NAHAR/ÇAY — İKİ AYRI MƏNTİQ.
///
/// <para>
/// <b>Nə sınmışdı (ölçüldü, 2026-09-21).</b> Aylıq şəxsi icazə cəmi bütün
/// <c>leave_requests</c> sətirlərini toplayırdı — növ süzgəci YOX idi. Bir nahar
/// 60 dəqiqədir və ayda ~22 iş günü var, yəni yalnız naharlar ~1320 dəqiqə edir.
/// <c>MONTHLY_LEAVE_MINUTES_LIMIT</c> isə 240 dəqiqədir (4 saat): hədd ayın İKİNCİ
/// günündə dolurdu və işçi bundan sonra hər fasilədə «aylıq hədd aşıldı» alırdı.
/// Yəni qayda mövcud idi, lakin faktiki olaraq mənasız işləyirdi.
/// </para>
///
/// <para>
/// Düzgün model: <b>aylıq 4 saat</b> yalnız ŞƏXSİ İCAZƏdir (<c>break_kind IS NULL</c>);
/// <b>nahar/çay</b> isə öz müddəti, öz gündəlik sayı və öz soyuması ilə idarə olunur.
/// </para>
///
/// <para>
/// Test DB tələb etmir: qayda SQL mətnində kilidlənir (layihə naxışı —
/// <c>PermissionServiceSchemaTests</c>).
/// </para>
/// </summary>
public class MonthlyLeaveQuotaExcludesBreaksTests
{
    [Fact]
    public void The_monthly_sum_counts_only_personal_leave()
    {
        var sql = SupabaseLeaveQuotaReader.SelectMonthlyUsedSql;

        Assert.Contains("break_kind IS NULL", sql, StringComparison.Ordinal);
        Assert.Contains("kompasos.leave_types", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>LEFT JOIN</c> məcburidir: növü silinmiş köhnə sətir <c>INNER JOIN</c> ilə
    /// cəmdən TAMAMİLƏ düşərdi və aylıq hədd həmin dəqiqələri heç vaxt görməzdi.
    /// Fail-closed davranış budur — naməlum növ şəxsi icazə sayılır.
    /// </summary>
    [Fact]
    public void An_orphaned_leave_type_still_counts_against_the_quota()
    {
        var sql = SupabaseLeaveQuotaReader.SelectMonthlyUsedSql;

        Assert.Contains("LEFT JOIN", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("INNER JOIN", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Yalnız TAMAMLANMIŞ icazə sayılır (<c>total_minutes IS NOT NULL</c>) və ay
    /// sərhədi YARI-AÇIQdır. Bu iki bənd əvvəlki düzəlişlərin nəticəsidir; növ süzgəci
    /// əlavə edilərkən sükutla itməməlidir.
    /// </summary>
    [Fact]
    public void The_earlier_guarantees_survive_the_new_filter()
    {
        var sql = SupabaseLeaveQuotaReader.SelectMonthlyUsedSql;

        Assert.Contains("total_minutes IS NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains(">= @monthStart", sql, StringComparison.Ordinal);
        Assert.Contains("<  @monthEnd", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Gündəlik say sorğusu isə TAM ƏKSİNƏ — məhz fasilə növünə görə süzülür.
    /// İkisi bir-birini tamamlayır: biri fasiləni çıxarır, digəri yalnız onu sayır.
    /// </summary>
    [Fact]
    public void The_daily_break_counter_filters_by_kind()
    {
        Assert.Contains("break_type = @breakType",
            SupabaseLeaveQuotaReader.SelectBreaksStartedSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Miqrasiya olmadan düzəliş YARIMÇIQDIR.</b> SQL süzgəci <c>break_kind</c>-a
    /// söykənir; canlı bazada həmin sütun bütün sətirlərdə NULL idi, yəni kod düzəlsə də
    /// davranış dəyişməzdi (hər şey «şəxsi icazə» olaraq qalardı). Bu test iki hissənin
    /// birlikdə getməsini təmin edir.
    /// </summary>
    [Fact]
    public void The_backfill_migration_ships_with_the_code_change()
    {
        var path = Path.Combine(RepoRoot(), "installer", "migrations", "019-break-kind-separation.sql");
        Assert.True(File.Exists(path), "019-break-kind-separation.sql yoxdur.");

        var text = File.ReadAllText(path, Encoding.UTF8);
        Assert.Contains("break_kind = 'LUNCH'", text, StringComparison.Ordinal);
        Assert.Contains("break_kind = 'TEA'", text, StringComparison.Ordinal);
        // Operatorun əl ilə təyin etdiyi dəyər üstündən yazılmamalıdır.
        Assert.Contains("break_kind IS NULL", text, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);

        Assert.NotNull(dir);
        return dir!;
    }
}
