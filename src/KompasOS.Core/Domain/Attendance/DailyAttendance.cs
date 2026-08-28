// ---------------------------------------------------------------------------
// SPEC bölmə 3 — Gündəlik Tabel üçün İşçi-Səviyyəli Xam Faktlar.
// ---------------------------------------------------------------------------
// Python-daki <c>AttendanceFact</c>-in birbaşa qarşılığı. Use case bu strukturu
// davamiyyət/icazə/növbə repo-larından yığır və <see cref="AttendanceFact.DeriveStatus"/>
// onu tabel statusuna çevirir.
//
// Ayrı olması QƏSDƏNDİR: çevirmə qaydası SAF funksiyadır və testdə DB olmadan
// yoxlana bilir. Sırf oxu-yönümlü — hadisə çıxarmır, aqreqat da deyil.
// ---------------------------------------------------------------------------
#nullable enable
using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// SPEC bölmə 3 — bir işçinin bir günə aid xam faktları («DailyAttendance»).
/// <para>
/// «Faktiki tabel sətrini» avtomatik çıxaran girişdir. HR-ın TƏSDİQLƏDİYİ illik
/// məzuniyyət (<see cref="OnAnnualLeave"/>) ötəri check-in siqnalından üstündür
/// (DEEP-GAP D1): əvvəlki portun kök səbəbi bunun əksi idi — sistem öz təsdiqini
/// e'tibarsız sayıb «qayıb» yazırdı.
/// </para>
/// </summary>
public sealed record AttendanceFact(
    Guid EmployeeId,
    bool PlannedOff,
    bool HasVerifiedCheckIn = false,
    bool IsPendingVerification = false,
    bool IsCurrentlyOutside = false,
    bool IsLate = false,
    int LateMinutes = 0,
    bool DayIsOver = true,
    bool OnAnnualLeave = false)
{
    /// <summary>
    /// Faktlardan tabel statusunu çıxarır (bölmə 3, 4).
    /// <para>
    /// Sıralama vacibdir: «hazırda xaricdə» olmaq işə gəlməyi ƏVƏZ ETMİR — işçi
    /// əvvəlcə təsdiqlənib, sonra icazəyə çıxıb. <see cref="OnAnnualLeave"/>
    /// <see cref="IsCurrentlyOutside"/>-dan DƏRHAL SONRA, hər cür check-in
    /// siqnalından ƏVVƏL yoxlanır (DEEP-GAP D1): HR-ın TƏSDİQLƏDİYİ məzuniyyət
    /// qeydi ötəri check-in siqnallarından üstündür.
    /// </para>
    /// </summary>
    public AutoAttendanceStatus DeriveStatus()
    {
        if (IsCurrentlyOutside) return AutoAttendanceStatus.Outside;
        if (OnAnnualLeave) return AutoAttendanceStatus.AnnualLeave;
        if (HasVerifiedCheckIn)
        {
            if (PlannedOff) return AutoAttendanceStatus.Unplanned;
            return IsLate ? AutoAttendanceStatus.Late : AutoAttendanceStatus.Verified;
        }
        if (IsPendingVerification) return AutoAttendanceStatus.Pending;
        if (PlannedOff) return AutoAttendanceStatus.OffDay;
        // Gün hələ bitməyibsə «qayıb» demək tezdir — işçi sonra gələ bilər.
        return DayIsOver ? AutoAttendanceStatus.Absent : AutoAttendanceStatus.Pending;
    }

    /// <summary>Fakti tabel sətrinə çevirir.</summary>
    public SheetLine ToLine()
    {
        var status = DeriveStatus();
        return new SheetLine(
            EmployeeId: EmployeeId,
            AutoStatus: status,
            PlannedOff: PlannedOff,
            LateMinutes: status == AutoAttendanceStatus.Late ? LateMinutes : 0);
    }
}

/// <summary>Faktlar → tabel sətirləri (ön-doldurmanın saf hissəsi).</summary>
public static class DailyAttendanceExtensions
{
    public static IReadOnlyList<SheetLine> BuildLines(IEnumerable<AttendanceFact> facts)
    {
        var list = new List<SheetLine>();
        foreach (var f in facts) list.Add(f.ToLine());
        return list;
    }
}
