using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Audit yazısını udan test qoşqusu.
///
/// <para>
/// <b>Niyə lazım oldu:</b> K-06 düzəlişi <see cref="KompasOS.Infrastructure.Database.SupabasePermissionService"/>-ə
/// məcburi <see cref="IAuditLog"/> asılılığı əlavə etdi (icazə verilməsi/geri alınması
/// dəyişməz jurnala düşməlidir). Mövcud testlərin əksəriyyəti SQL sabitlərini yoxlayır və
/// auditlə maraqlanmır — onlar üçün bu qoşqu kifayətdir.
/// </para>
///
/// <para>
/// Auditin HƏQİQƏTƏN yazıldığını yoxlayan testlər ayrıca <c>RecordingAudit</c> istifadə edir
/// (bax <c>PermissionAuditTests</c>) — bu sinif heç nə yazmadığı üçün onları ötürə bilməz.
/// </para>
/// </summary>
internal sealed class NoopAudit : IAuditLog
{
    public static readonly NoopAudit Instance = new();

    private NoopAudit() { }

    public Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
