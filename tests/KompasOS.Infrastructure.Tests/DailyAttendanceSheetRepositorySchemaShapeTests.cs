using System;
using System.Linq;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Infrastructure.Database;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabaseDailyAttendanceSheetRepository"/> və
/// <see cref="SupabaseAttendanceFactProvider"/> — sxem müqaviləsi.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> gündəlik tabel portunun əvvəl HEÇ BİR implementasiyası
/// yox idi — nə produksiya, nə test. Yeni adapterlər canlı sxemə qarşı yazılıb; aşağıdakı
/// testlər cədvəl və sütun adlarını KİLİDLƏYİR ki, səhv ad runtime-da Postgres <c>42703</c>
/// («column does not exist») kimi üzə çıxmasın — məhz belə bir səhv RBAC servisini
/// aylarla sınıq saxlamışdı.
/// </para>
/// </summary>
public class DailyAttendanceSheetRepositorySchemaShapeTests
{
    // ─────────────── cədvəl / sütun adları ───────────────

    [Theory]
    [InlineData("kompasos.daily_attendance_sheets")]
    [InlineData("s.sheet_date")]
    [InlineData("s.is_confirmed")]
    [InlineData("s.confirmed_by")]
    [InlineData("s.confirmed_at")]
    [InlineData("s.manager_note")]
    public void Sheet_Select_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseDailyAttendanceSheetRepository.SheetColumns, StringComparison.Ordinal);

    [Theory]
    [InlineData("kompasos.daily_attendance_sheet_lines")]
    [InlineData("l.employee_id")]
    [InlineData("l.auto_status")]
    [InlineData("l.planned_off")]
    [InlineData("l.manager_note")]
    public void Line_Select_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseDailyAttendanceSheetRepository.LineColumns, StringComparison.Ordinal);

    /// <summary>
    /// Oxu sırası mapper-in ordinal gözləntisinə bağlıdır — sütun əlavə/silinsə
    /// <c>ReadHeader</c> səhv sahəni oxuyar və bu, HEÇ BİR xəta vermədən yanlış data verər.
    /// </summary>
    [Fact]
    public void Sheet_Select_Has_Exactly_Eight_Columns()
    {
        var selectList = SupabaseDailyAttendanceSheetRepository.SheetColumns
            .Split("FROM", StringSplitOptions.None)[0]
            .Replace("SELECT", string.Empty, StringComparison.Ordinal);
        Assert.Equal(8, selectList.Split(',').Length);
    }

    [Fact]
    public void Line_Select_Has_Exactly_Four_Columns()
    {
        var selectList = SupabaseDailyAttendanceSheetRepository.LineColumns
            .Split("FROM", StringSplitOptions.None)[0]
            .Replace("SELECT", string.Empty, StringComparison.Ordinal);
        Assert.Equal(4, selectList.Split(',').Length);
    }

    // ─────────────── UNIQUE açarları ───────────────

    /// <summary>
    /// Başlığın upsert-i <c>(store_id, sheet_date)</c> UNIQUE-inə oturmalıdır — <c>id</c>
    /// üzərində olsaydı, eyni gün üçün ikinci sətir yaranar və mağazanın İKİ tabeli olardı.
    /// </summary>
    [Fact]
    public void Sheet_Upsert_Uses_The_Store_Plus_Date_Unique_Key() =>
        Assert.Contains("ON CONFLICT (store_id, sheet_date)",
            SupabaseDailyAttendanceSheetRepository.UpsertSheetSql, StringComparison.Ordinal);

    [Fact]
    public void Line_Upsert_Uses_The_Sheet_Plus_Employee_Unique_Key() =>
        Assert.Contains("ON CONFLICT (sheet_id, employee_id)",
            SupabaseDailyAttendanceSheetRepository.UpsertLineSql, StringComparison.Ordinal);

    /// <summary>
    /// <c>RETURNING id</c> olmadan sətirlər AQREQATIN id-sinə bağlanardı; halbuki UNIQUE
    /// toqquşmasında baza MÖVCUD sətrin id-sini saxlayır və sətirlər sahibsiz qalardı.
    /// </summary>
    [Fact]
    public void Sheet_Upsert_Returns_The_Surviving_Row_Id() =>
        Assert.Contains("RETURNING id",
            SupabaseDailyAttendanceSheetRepository.UpsertSheetSql, StringComparison.Ordinal);

    /// <summary>Tabeldən çıxarılmış işçinin köhnə sətri silinməlidir.</summary>
    [Fact]
    public void Removed_Lines_Are_Deleted() =>
        Assert.Contains("NOT (employee_id = ANY(@keep))",
            SupabaseDailyAttendanceSheetRepository.DeleteRemovedLinesSql, StringComparison.Ordinal);

    // ─────────────── status mapping ───────────────

    /// <summary>
    /// <c>auto_status</c> sərbəst <c>text</c>-dir (CHECK YOXDUR) — yəni bazanın özü səhv
    /// dəyəri tutmur. Round-trip testi yeganə qorunmadır.
    /// </summary>
    [Fact]
    public void Every_Status_Round_Trips_Through_The_Database_Text()
    {
        foreach (var status in Enum.GetValues<AutoAttendanceStatus>())
        {
            var raw = SupabaseDailyAttendanceSheetRepository.ToDbStatus(status);
            Assert.Equal(status, SupabaseDailyAttendanceSheetRepository.FromDbStatus(raw));
        }
    }

    [Fact]
    public void Database_Text_Values_Are_Unique()
    {
        var values = Enum.GetValues<AutoAttendanceStatus>()
            .Select(SupabaseDailyAttendanceSheetRepository.ToDbStatus)
            .ToList();
        Assert.Equal(values.Count, values.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// Naməlum status SÜKUTLA <c>Absent</c>-ə düşməməlidir — belə davranış işçini qayıb
    /// elan edib maaşdan gün silərdi.
    /// </summary>
    [Fact]
    public void Unknown_Database_Text_Fails_Loudly()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SupabaseDailyAttendanceSheetRepository.FromDbStatus("SOMETHING_NEW"));
        Assert.Contains("SOMETHING_NEW", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_Enum_Member_Fails_Loudly() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SupabaseDailyAttendanceSheetRepository.ToDbStatus((AutoAttendanceStatus)99));

    // ─────────────── ön-doldurma sorğusu ───────────────

    [Theory]
    [InlineData("kompasos.employees")]
    [InlineData("kompasos.attendance_records")]
    [InlineData("kompasos.shift_assignments")]
    [InlineData("kompasos.annual_leave_requests")]
    [InlineData("kompasos.leave_requests")]
    [InlineData("kompasos.stores")]
    public void Facts_Query_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseAttendanceFactProvider.FactsSql, StringComparison.Ordinal);

    /// <summary>
    /// Siyahı İŞÇİ REYESTRİNDƏN başlamalıdır. Davamiyyət cədvəlindən başlasaydı, işə
    /// gəlməyən adamın sətri ümumiyyətlə olmadığı üçün o, tabeldə GÖRÜNMƏZDİ — yəni
    /// tabelin tapmalı olduğu yeganə hal itərdi.
    /// </summary>
    [Fact]
    public void Facts_Query_Starts_From_The_Employee_Roster()
    {
        var fromIndex = SupabaseAttendanceFactProvider.FactsSql
            .IndexOf("FROM kompasos.employees", StringComparison.Ordinal);
        var attendanceIndex = SupabaseAttendanceFactProvider.FactsSql
            .IndexOf("kompasos.attendance_records", StringComparison.Ordinal);
        Assert.True(fromIndex > 0, "Sorğu `FROM kompasos.employees` ilə başlamalıdır.");
        Assert.True(attendanceIndex > fromIndex,
            "Davamiyyət cədvəli LEFT JOIN kimi SONRA gəlməlidir, əsas cədvəl kimi yox.");
        Assert.Contains("LEFT JOIN kompasos.attendance_records",
            SupabaseAttendanceFactProvider.FactsSql, StringComparison.Ordinal);
    }

    /// <summary>Növbə təyinatı da LEFT JOIN olmalıdır — plan yazılmayan işçi düşməsin.</summary>
    [Fact]
    public void Shift_Assignment_Is_Optional() =>
        Assert.Contains("LEFT JOIN kompasos.shift_assignments",
            SupabaseAttendanceFactProvider.FactsSql, StringComparison.Ordinal);

    /// <summary>Yalnız TƏSDİQLƏNMİŞ məzuniyyət sətri işçini məzuniyyətdə sayır.</summary>
    [Fact]
    public void Only_Approved_Annual_Leave_Counts() =>
        Assert.Contains("alr.status = 'APPROVED'",
            SupabaseAttendanceFactProvider.FactsSql, StringComparison.Ordinal);

    /// <summary>
    /// Tarix müqayisəsi mağazanın saat qurşağındadır — UTC-yə görə hesablansaydı, axşam
    /// verilən icazə sabahkı günə düşərdi.
    /// </summary>
    [Fact]
    public void Leave_Date_Is_Compared_In_The_Store_Timezone() =>
        Assert.Contains("AT TIME ZONE st.timezone",
            SupabaseAttendanceFactProvider.FactsSql, StringComparison.Ordinal);

    /// <summary>Deaktiv işçi tabelə düşmür.</summary>
    [Fact]
    public void Inactive_Employees_Are_Excluded() =>
        Assert.Contains("e.is_active = true",
            SupabaseAttendanceFactProvider.FactsSql, StringComparison.Ordinal);
}
