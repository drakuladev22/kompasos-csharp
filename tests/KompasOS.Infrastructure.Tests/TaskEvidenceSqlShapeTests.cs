using System;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Tapşırıq sübutu <c>task_evidence</c>-ə YAZILIR (canlı QA, 2026-09-26).
///
/// <para>
/// Əvvəl <c>SupabaseTaskRepository.SaveAsync</c> sübutu qəsdən yazmırdı («sonra öz portunu
/// alacaq») — işçi sübut göndərirdi, yoxlayan boş siyahı görüb kor-koranə təsdiqləyirdi.
/// Bu testlər sorğunun formasını kilidləyir: sətir tapşırığa bağlanır, yükləyici icraçıdır,
/// vaxtı isə SERVER qoyur (TIME-1 — client vaxtı yazılmır).
/// </para>
/// </summary>
public class TaskEvidenceSqlShapeTests
{
    private static string Squeeze(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    [Fact]
    public void New_evidence_is_inserted_for_the_task_by_its_assignee_without_a_client_timestamp()
    {
        var sql = Squeeze(SupabaseTaskRepository.InsertNewEvidenceSql);

        Assert.Contains("INSERT INTO kompasos.task_evidence (task_id, file_url, uploaded_by)", sql, StringComparison.Ordinal);
        Assert.Contains("SELECT @taskId, u.url, @uploadedBy", sql, StringComparison.Ordinal);
        Assert.Contains("unnest(@urls)", sql, StringComparison.Ordinal);
        // Təkrar saxlama eyni sübutu ikiqat yazmır.
        Assert.Contains("WHERE NOT EXISTS", sql, StringComparison.Ordinal);
        Assert.Contains("ev.task_id = @taskId AND ev.file_url = u.url", sql, StringComparison.Ordinal);
        // uploaded_at DB defoltudur (now()) — client vaxtı SQL-ə daxil olmur.
        Assert.DoesNotContain("uploaded_at", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Stale_evidence_is_deleted_only_for_this_task()
    {
        var sql = Squeeze(SupabaseTaskRepository.DeleteStaleEvidenceSql);

        Assert.Contains("DELETE FROM kompasos.task_evidence ev", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE ev.task_id = @taskId", sql, StringComparison.Ordinal);
        Assert.Contains("NOT (ev.file_url = ANY(@urls))", sql, StringComparison.Ordinal);
    }
}
