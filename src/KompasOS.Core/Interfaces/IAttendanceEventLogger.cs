using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `daily_attendance.py` və `attendance_events` cədvəlinin C# ekvivalenti.
/// İşçinin gün ərzindəki hərəkət nöqtələrini vaxt ölçmə üçün yazır:
/// gün başlanğıcı, fasiləyə çıxış, fasilədən qayıdış, gün sonu.
/// </summary>
/// <remarks>
/// Yazılan hər sətir <b>immutable audit</b>-dir — dəyişdirilməz. Vaxtı server_now-dan
/// götürməli (Python `Clock.now()`) — istifadəçi klikinin timestamp-ı deyil, çünki
/// klient saatı manipulyasiya oluna bilər.
/// </remarks>
public interface IAttendanceEventLogger
{
    Task LogAsync(AttendanceEvent evt, CancellationToken cancellationToken = default);
}

public enum AttendanceEventType
{
    /// <summary>Səhər gün başlanğıcı (login → home ekran açıldı).</summary>
    SessionStart = 0,
    /// <summary>Fasiləyə çıxış (break PIN daxil edildi, lock overlay göstərildi).</summary>
    BreakStart = 1,
    /// <summary>Fasilədən qayıdış (lock overlay-də PIN daxil edildi, home bərpa).</summary>
    BreakEnd = 2,
    /// <summary>Gün sonu / məcburi çıxış (logout basıldı).</summary>
    SessionEnd = 3,
}

public sealed record AttendanceEvent(
    Guid TenantId,
    Guid EmployeeId,
    Guid? StoreId,
    AttendanceEventType Type,
    DateTimeOffset OccurredAtUtc,
    string? DeviceUuid = null,
    string? Note = null);
