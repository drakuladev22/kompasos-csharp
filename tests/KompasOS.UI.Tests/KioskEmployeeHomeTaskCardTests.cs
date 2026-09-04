using System;
using KompasOS.Core.Domain.Tasks;
using KompasOS.UI.Services.Kiosk;
using Xunit;
using TaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;

namespace KompasOS.UI.Tests;

/// <summary>
/// Kiosk «Tapşırıqlar» kartının SƏTİR PROYEKSİYASI.
/// <para>
/// Repozitoriya süzgəci ayrıca test olunur (Core.Tests / Infrastructure.Tests); burada
/// yoxlanılan — gələn <see cref="TaskItem"/>-in kart sətrinə necə çevrilməsidir.
/// Kritik hal: gecikmiş tapşırığın gecikmə FAKTININ göstərilməsi — quru tarix («02.08»)
/// işçiyə son tarixin keçdiyini demir.
/// </para>
/// </summary>
public class KioskEmployeeHomeTaskCardTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Manager = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Vaxti_Kecmis_Tapsiriq_Tarix_Deyil_FAKT_Gosterir()
    {
        Assert.Equal("Vaxtı keçib", EmployeeHomeDataLoader.DeadlineLabel(Now.AddMinutes(-1), Now));
    }

    [Fact]
    public void Bugunku_Son_Tarix_Bu_Gun_Yazilir()
    {
        Assert.Equal("Bu gün", EmployeeHomeDataLoader.DeadlineLabel(Now.AddHours(6), Now));
    }

    [Fact]
    public void Sabahki_Son_Tarix_Sabah_Yazilir()
    {
        // 18 saat sonra = ertəsi gün 06:00 (UTC) — saat fərqi 24-dən azdır, LAKİN təqvim
        // günü dəyişib. İşçinin gözlədiyi cavab təqvim günüdür.
        Assert.Equal("Sabah", EmployeeHomeDataLoader.DeadlineLabel(Now.AddHours(18), Now));
    }

    [Fact]
    public void Uzaq_Son_Tarix_Gun_Ay_Kimi_Gosterilir()
    {
        var label = EmployeeHomeDataLoader.DeadlineLabel(new DateTimeOffset(2026, 9, 4, 9, 0, 0, TimeSpan.Zero), Now);

        Assert.Matches(@"^\d{2}\.\d{2}$", label);
    }

    [Fact]
    public void Tesdiq_Gozleyen_Tapsiriq_TAMAMLANDI_Kimi_Isarelenmir()
    {
        // `EVIDENCE_SUBMITTED` rədd edilə bilər — «tamamlandı» kimi göstərmək işçini
        // yenidən göndərmə ehtiyacından xəbərsiz qoyardı.
        var task = new TaskItem(
            taskId: Guid.NewGuid(), tenantId: Tenant, title: "Vitrin yenilənməsi",
            assigneeId: Employee, assignedBy: Manager,
            deadline: Now.AddDays(1), createdAt: Now.AddDays(-1));
        task.SubmitEvidence(new[] { "https://example/e1.jpg" }, Now);

        var row = EmployeeHomeDataLoader.ToTaskRow(task, Now);

        Assert.Equal(TaskStatus.EvidenceSubmitted, task.Status);
        Assert.False(row.IsDone);
        Assert.Equal("Vitrin yenilənməsi", row.Title);
    }
}
