using System;
using KompasOS.Core.Domain.Tasks;
using KompasOS.UI.ViewModels.Tasks;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Tapşırıq sübutu YOXLAYANA ÇATMALIDIR (canlı QA, 2026-09-26).
///
/// <para>
/// İşçi «Kassa zonası təmizləndi, 16:15-də yoxlandı» yazıb göndərdi; status «Təsdiq
/// gözləyir»ə keçdi, yoxlayan isə «Sübut əlavə edilməyib» gördü və təsdiq dialoqunda da
/// eyni mətn çıxdı — yəni kor-koranə təsdiq. Kök səbəb repozitoriyada idi (sübut
/// <c>task_evidence</c>-ə yazılmırdı, bax <c>TaskEvidenceSqlShapeTests</c>); burada isə
/// sübut gələndə ekranın onun MƏZMUNUNU göstərdiyi kilidlənir.
/// </para>
/// </summary>
public class TaskEvidenceReachesTheReviewerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);

    private static TaskItem Task(params string[] evidence)
    {
        var task = new TaskItem(
            taskId: Guid.NewGuid(), tenantId: Guid.NewGuid(), title: "Kassa zonasını təmizlə",
            assigneeId: Guid.NewGuid(), assignedBy: Guid.NewGuid(),
            deadline: T0.AddDays(2), createdAt: T0);
        if (evidence.Length > 0) task.SubmitEvidence(evidence, T0.AddHours(1));
        return task;
    }

    private static TaskRow Row(TaskItem task) => new(task, _ => "QA Menecer", _ => "Enza", T0.AddHours(2));

    [Fact]
    public void The_approval_summary_carries_the_evidence_itself()
    {
        var row = Row(Task("Kassa zonası təmizləndi, 16:15-də yoxlandı."));

        Assert.True(row.HasEvidence);
        Assert.Equal("Sübut", row.EvidenceLabel);
        Assert.Equal("Kassa zonası təmizləndi, 16:15-də yoxlandı.", row.EvidenceSummary);
    }

    [Fact]
    public void Several_items_are_counted_and_all_shown()
    {
        var row = Row(Task("foto: https://x/1.jpg", "foto: https://x/2.jpg"));

        Assert.Equal("Sübut (2)", row.EvidenceLabel);
        Assert.Contains("https://x/1.jpg", row.EvidenceSummary, StringComparison.Ordinal);
        Assert.Contains("https://x/2.jpg", row.EvidenceSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_evidence_the_summary_says_so()
    {
        var row = Row(Task());

        Assert.False(row.HasEvidence);
        Assert.Equal("Sübut əlavə edilməyib", row.EvidenceSummary);
    }
}
