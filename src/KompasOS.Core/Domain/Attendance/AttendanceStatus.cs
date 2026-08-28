#nullable enable
namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// SPEC bölmə 4 — Morning Check-in vəziyyət maşını.
/// <para>
/// Python-daki <c>CheckInStatus</c>-in birbaşa qarşılığı. Vəziyyət keçidləri:
/// <list type="number">
///   <item><see cref="NotStarted"/> — Günə Başlamayıb (⚪).</item>
///   <item><see cref="PendingVerification"/> — Kamera Operatoru təsdiqini gözləyir (🟡).</item>
///   <item><see cref="Verified"/> — Mağazada (🟢).</item>
///   <item><see cref="Rejected"/> — DB enum-u ilə paritet üçün saxlanılır; domen
///     <c>reject()</c> əməliyyatı statusu <see cref="NotStarted"/>-a qaytarır (bölmə 4:
///     «status ⚪ Günə Başlamayıb-a QAYIDIR»), lakin köhnə/xarici sətir mapper-i çökməsin
///     deyə üzv burada QƏSDƏN mövcuddur.</item>
/// </list>
/// </para>
/// </summary>
public enum AttendanceStatus
{
    NotStarted = 0,
    PendingVerification = 1,
    Verified = 2,
    Rejected = 3
}

/// <summary>
/// SPEC bölmə 3 — Gündəlik Mağaza Tabelində sətrin AVTOMATİK statusu
/// (Python <c>AutoAttendanceStatus</c>).
/// <para>
/// Fiziki iştirak, plan uyğunluğu və HR-təsdiqli illik məzuniyyət tələblərini
/// birləşdirir. Tabel sütunu <c>daily_attendance_sheet_lines.auto_status</c> ilə
/// eyni dəyər siyahısıdır.
/// </para>
/// </summary>
public enum AutoAttendanceStatus
{
    /// <summary>🟢 Mağazada.</summary>
    Verified = 0,
    /// <summary>🟢 Gecikib — hesabat üçün, ayrıca cərimə yaratmır.</summary>
    Late = 1,
    /// <summary>🔵 Xaricdə — icazə/qayıdış axınında.</summary>
    Outside = 2,
    /// <summary>🔴 İcazəsiz qayıb.</summary>
    Absent = 3,
    /// <summary>⚪ İstirahət.</summary>
    OffDay = 4,
    /// <summary>🟡 Təsdiq gözləyir — gün bitməyibsə, «qayıb» yazılmır.</summary>
    Pending = 5,
    /// <summary>⚠️ Planlanmamış iş — plan=istirahət, fakt=təsdiqlənmiş.</summary>
    Unplanned = 6,
    /// <summary>🟣 Məzuniyyətdə — HR-in TƏSDİQLƏDİYİ illik məzuniyyət (DEEP-GAP D1).</summary>
    AnnualLeave = 7
}

/// <summary>
/// <see cref="AutoAttendanceStatus"/> üçün genişləndirmə köməkçiləri.
/// «Faktiki işlənilən gün» qaydası burada mərkəzləşdirilib.
/// </summary>
public static class AutoAttendanceStatusExtensions
{
    /// <summary>
    /// Davamiyyət hesabatında sabit «işlənilən» sayılan statuslar.
    /// <see cref="AutoAttendanceStatus.AnnualLeave"/> QƏSDƏN BURADA YOXDUR:
    /// cavab Root parametrindən (<c>ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY</c>) asılıdır,
    /// ona görə <see cref="CountsAsWorkedWith"/> istifadə olunur.
    /// </summary>
    public static bool CountsAsWorked(this AutoAttendanceStatus status) =>
        status is AutoAttendanceStatus.Verified
               or AutoAttendanceStatus.Late
               or AutoAttendanceStatus.Outside
               or AutoAttendanceStatus.Unplanned;

    /// <summary>
    /// Root-parametrli variant: yalnız <see cref="AutoAttendanceStatus.AnnualLeave"/>
    /// üçün ayrı davranış — qalan hallarda <see cref="CountsAsWorked"/> ilə eyni.
    /// </summary>
    public static bool CountsAsWorkedWith(this AutoAttendanceStatus status, bool annualLeaveCounts)
    {
        if (status == AutoAttendanceStatus.AnnualLeave) return annualLeaveCounts;
        return status.CountsAsWorked();
    }

    /// <summary>Ekranda göstərilən Azərbaycan dilində qısa etiket.</summary>
    public static string LabelAz(this AutoAttendanceStatus status) => status switch
    {
        AutoAttendanceStatus.Verified => "🟢 Mağazada",
        AutoAttendanceStatus.Late => "🟢 Gecikib",
        AutoAttendanceStatus.Outside => "🔵 Xaricdə",
        AutoAttendanceStatus.Absent => "🔴 İcazəsiz qayıb",
        AutoAttendanceStatus.OffDay => "⚪ İstirahət",
        AutoAttendanceStatus.Pending => "🟡 Təsdiq gözləyir",
        AutoAttendanceStatus.Unplanned => "⚠️ Planlanmamış iş",
        AutoAttendanceStatus.AnnualLeave => "🟣 Məzuniyyətdə",
        _ => status.ToString()
    };
}
